using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Agni.Core;

namespace Agni.Emit;

internal sealed class KeeperTypeWriter
{
    public const string ReceiverName = "$self";

    private const MethodAttributes Hidden = MethodAttributes.Assembly | MethodAttributes.HideBySig;

    private readonly List<MethodWriter> _methods = [];
    private readonly List<MethodWriter> _getters = [];
    private readonly List<MethodWriter> _setters = [];

    internal KeeperTypeWriter(ClassWriter enclosing, CoreDataType keeper)
    {
        if (keeper.TypeArguments.Count != 0 || keeper.IsChoice || keeper.Cases.Count != 1)
        {
            throw new InvalidOperationException("The keeper " + keeper.Name + " is not a plain keeper the code generator can write.");
        }

        Enclosing = enclosing;
        Name = keeper.Name;
        IsPublic = keeper.IsPublic;
        Type = DataTypes.ClrTypeOf(keeper.Name, 0);
        Fields = [.. keeper.Cases[0].Fields.Select(static f => new NamedParameter(f.Name, CodeGenerator.ClrTypeOf(f.Type)))];

        Constructor = Define(".ctor", ClrType.Void, Hidden | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, Fields);
        Constructor.LoadReceiver();
        Constructor.CallSequenceBaseConstructor(BaseType);
        for (int i = 0; i < Fields.Count; i++)
        {
            Constructor.LoadReceiver();
            Constructor.LoadArgument(i + 1);
            Constructor.StoreKeeperField(this, i);
        }

        Constructor.Return();

        for (int i = 0; i < Fields.Count; i++)
        {
            MethodWriter getter = Define("$get$" + Fields[i].Name, Fields[i].Type, Hidden, []);
            getter.LoadReceiver();
            getter.LoadKeeperField(this, i);
            getter.Return();
            _getters.Add(getter);

            MethodWriter setter = Define("$set$" + Fields[i].Name, ClrType.Void, Hidden, [new NamedParameter("value", Fields[i].Type)]);
            setter.LoadReceiver();
            setter.LoadArgument(1);
            setter.StoreKeeperField(this, i);
            setter.Return();
            _setters.Add(setter);
        }
    }

    public static ClrType BaseType { get; } = ClrType.Runtime(RuntimeData.Namespace, "AgniKeeper");

    public static ClrType ChecksType { get; } = ClrType.Runtime(RuntimeData.Namespace, "KeeperChecks");

    public ClassWriter Enclosing { get; }

    public string Name { get; }

    public bool IsPublic { get; }

    public ClrType Type { get; }

    public string Key => Type.Key;

    public IReadOnlyList<NamedParameter> Fields { get; }

    public MethodWriter Constructor { get; }

    public IReadOnlyList<MethodWriter> Methods => _methods;

    public MethodWriter Getter(int field) => _getters[field];

    public MethodWriter Setter(int field) => _setters[field];

    public MethodWriter DefineFunction(string name, ClrType returnType, IReadOnlyList<NamedParameter> parameters)
    {
        if (parameters.Count == 0 || !parameters[0].Type.Equals(Type))
        {
            throw new InvalidOperationException("The keeper function " + name + " must take its keeper first.");
        }

        if (_methods.Any(m => string.Equals(m.Name, name, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("The keeper " + Name + " already has a method named " + name + ".");
        }

        return Define(name, returnType, Hidden, parameters.Skip(1).ToList());
    }

    public static bool IsKeeperFunction(CoreFunction function, IReadOnlyDictionary<string, KeeperTypeWriter> keepers, out KeeperTypeWriter keeper)
    {
        keeper = null!;
        if (function.IsAsync || function.IsSequence || function.IsPromise || function.IsLemma || function.TypeParameters.Count != 0
            || function.Parameters.Count == 0 || function.Kind != CoreFunctionKind.Function)
        {
            return false;
        }

        CoreLocal first = function.Parameters[0];
        if (!string.Equals(first.Name, ReceiverName, StringComparison.Ordinal) || first.Kind != CoreLocalKind.Parameter
            || first.Type.Kind != CoreTypeKind.Record || first.Type.Arguments.Count != 0
            || !keepers.TryGetValue(first.Type.Name, out KeeperTypeWriter? found)
            || !function.Name.StartsWith(found.Name + ".", StringComparison.Ordinal))
        {
            return false;
        }

        keeper = found;
        return true;
    }

    private MethodWriter Define(string name, ClrType result, MethodAttributes attributes, IReadOnlyList<NamedParameter> parameters)
    {
        var method = new MethodWriter(Enclosing, name, result, [new NamedParameter(ReceiverName, Type), .. parameters], isRuntimeAsync: false)
        {
            Keeper = this,
            KeeperAttributes = attributes,
        };
        _methods.Add(method);
        return method;
    }
}

internal sealed record KeeperFieldInstruction(KeeperTypeWriter Keeper, int Field, bool Store) : Instruction;

internal sealed record NewKeeperInstruction(KeeperTypeWriter Keeper) : Instruction;

public sealed partial class MethodWriter
{
    internal KeeperTypeWriter? Keeper { get; init; }

    internal MethodAttributes KeeperAttributes { get; init; }

    internal int ReceiverCount => Keeper is null ? 0 : 1;

    internal void LoadKeeperField(KeeperTypeWriter keeper, int field)
    {
        CheckKeeperField(keeper, field);
        Track(1, 1);
        _instructions.Add(new KeeperFieldInstruction(keeper, field, Store: false));
    }

    internal void StoreKeeperField(KeeperTypeWriter keeper, int field)
    {
        CheckKeeperField(keeper, field);
        Track(2, 0);
        _instructions.Add(new KeeperFieldInstruction(keeper, field, Store: true));
    }

    internal void NewKeeper(KeeperTypeWriter keeper)
    {
        ArgumentNullException.ThrowIfNull(keeper);
        Track(keeper.Fields.Count, 1);
        _instructions.Add(new NewKeeperInstruction(keeper));
    }

    private void CheckKeeperField(KeeperTypeWriter keeper, int field)
    {
        ArgumentNullException.ThrowIfNull(keeper);
        if (!ReferenceEquals(Keeper, keeper))
        {
            throw new InvalidOperationException("Only the keeper's own methods may reach its private fields.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(field);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(field, keeper.Fields.Count);
    }
}

public sealed partial class ProgramWriter
{
    private readonly List<KeeperTypeWriter> _keepers = [];

    internal IReadOnlyList<KeeperTypeWriter> Keepers => _keepers;

    internal KeeperTypeWriter DefineKeeper(ClassWriter enclosing, CoreDataType keeper)
    {
        ArgumentNullException.ThrowIfNull(enclosing);
        ArgumentNullException.ThrowIfNull(keeper);
        CheckName(keeper.Name, nameof(keeper));
        if (!ReferenceEquals(enclosing.Program, this))
        {
            throw new ArgumentException("The enclosing class belongs to another program.", nameof(enclosing));
        }

        if (_keepers.Any(k => string.Equals(k.Name, keeper.Name, StringComparison.Ordinal))
            || DataTypes.Any(d => string.Equals(d.Name, keeper.Name, StringComparison.Ordinal)))
        {
            throw new ArgumentException("The type " + keeper.Name + " is already defined.", nameof(keeper));
        }

        var made = new KeeperTypeWriter(enclosing, keeper);
        _keepers.Add(made);
        return made;
    }
}

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<(KeeperTypeWriter, int), FieldDefinitionHandle> _keeperFieldRows = [];
    private readonly Dictionary<KeeperTypeWriter, FieldDefinitionHandle> _keeperFirstFields = new(ReferenceEqualityComparer.Instance);

    private void PlanKeepers()
    {
        foreach (KeeperTypeWriter keeper in _program.Keepers)
        {
            _dataTypeRows.Add(keeper.Key, MetadataTokens.TypeDefinitionHandle(_nextTypeRow++));
            _keeperFirstFields.Add(keeper, MetadataTokens.FieldDefinitionHandle(_nextFieldRow));
            for (int i = 0; i < keeper.Fields.Count; i++)
            {
                _keeperFieldRows.Add((keeper, i), MetadataTokens.FieldDefinitionHandle(_nextFieldRow++));
            }

            foreach (MethodWriter method in keeper.Methods)
            {
                _ownMethods.Add(method, MetadataTokens.MethodDefinitionHandle(_nextMethodRow++));
            }
        }
    }

    private void EmitKeepers(ImportScopeHandle rootScope, ref int parameterRow, ref int localVariableRow)
    {
        foreach (KeeperTypeWriter keeper in _program.Keepers)
        {
            TypeDefinitionHandle row = _dataTypeRows[keeper.Key];
            FieldDefinitionHandle firstField = _keeperFirstFields[keeper];
            _metadata.AddTypeDefinition(
                (keeper.IsPublic ? TypeAttributes.NestedPublic : TypeAttributes.NestedAssembly) | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                default,
                _metadata.GetOrAddString(keeper.Name[(keeper.Name.LastIndexOf('.') + 1)..]),
                TypeHandle(KeeperTypeWriter.BaseType),
                firstField,
                _ownMethods[keeper.Methods[0]]);
            _metadata.AddNestedType(row, MetadataTokens.TypeDefinitionHandle(_program.Classes.ToList().IndexOf(keeper.Enclosing) + 2));
            foreach (NamedParameter field in keeper.Fields)
            {
                var signature = new BlobBuilder();
                EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
                _metadata.AddFieldDefinition(FieldAttributes.Private, _metadata.GetOrAddString(field.Name), _metadata.GetOrAddBlob(signature));
            }

            foreach (MethodWriter method in keeper.Methods)
            {
                EmitMethod(method, rootScope, ref parameterRow, ref localVariableRow);
            }
        }
    }

    private bool EncodeKeeperInstruction(Instruction instruction, InstructionEncoder encoder)
    {
        switch (instruction)
        {
            case KeeperFieldInstruction field:
                encoder.OpCode(field.Store ? ILOpCode.Stfld : ILOpCode.Ldfld);
                encoder.Token(_keeperFieldRows[(field.Keeper, field.Field)]);
                return true;
            case NewKeeperInstruction made:
                encoder.OpCode(ILOpCode.Newobj);
                encoder.Token(_ownMethods[made.Keeper.Constructor]);
                return true;
            default:
                return false;
        }
    }
}
