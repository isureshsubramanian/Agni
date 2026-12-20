using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Agni.Core;

namespace Agni.Emit;

internal sealed record SequenceField(string Name, ClrType Type);

internal sealed class SequenceWriter
{
    private const MethodAttributes ConstructorAttributes = MethodAttributes.Assembly | MethodAttributes.HideBySig
        | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName;
    private const MethodAttributes InterfaceMethod = MethodAttributes.Public | MethodAttributes.HideBySig
        | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot;
    private const MethodAttributes OverrideMethod = MethodAttributes.Family | MethodAttributes.HideBySig | MethodAttributes.Virtual;

    private static readonly ClrType Enumerator = ClrType.Runtime("System.Collections", "IEnumerator");
    private static readonly ClrType Disposable = ClrType.Runtime("System", "IDisposable");

    public static readonly MethodTarget EnumeratorMoveNext = new(Enumerator, "MoveNext", false, ClrType.AgniBool, []);
    public static readonly MethodTarget EnumeratorDispose = new(Disposable, "Dispose", false, ClrType.Void, []);

    private readonly ClrType _item;
    private readonly ClrType _definition;
    private readonly Dictionary<LocalSlot, SequenceField> _savedLocals = [];
    private readonly Dictionary<CodeLabel, LocalSlot[]> _liveAtResume = [];

    public SequenceWriter(ClassWriter enclosing, CoreFunction function, int index)
    {
        Enclosing = enclosing;
        ParameterLimits = CodeGenBody.InterfaceLimits(function.TypeParameters);
        TypeParameters = [.. function.TypeParameters.Select(static p => p.Name)];
        string name = "$sequence$" + function.Name;
        if (TypeParameters.Count > 0)
        {
            name += "`" + TypeParameters.Count.ToString(CultureInfo.InvariantCulture);
        }

        _definition = ClrType.Defined("$sequence:" + index.ToString(CultureInfo.InvariantCulture), name);
        _item = CodeGenerator.ClrTypeOf(function.ReturnType.Arguments[0]);
        State = new SequenceField("$state", ClrType.ExitCode);
        Current = new SequenceField("$current", _item);
        Parameters = [.. function.Parameters.Select(static p =>
            new SequenceField("$parameter$" + p.Name, CodeGenerator.ClrTypeOf(p.Type)))];

        MethodWriter constructor = Define(".ctor", ClrType.Void, ConstructorAttributes,
            [.. function.Parameters.Select(static p => new NamedParameter(p.Name, CodeGenerator.ClrTypeOf(p.Type)))]);
        constructor.LoadReceiver();
        constructor.CallSequenceBaseConstructor(BaseType);
        for (int i = 0; i < Parameters.Count; i++)
        {
            constructor.LoadReceiver();
            constructor.LoadSequenceParameter(i);
            constructor.WriteSequenceField(Parameters[i]);
        }

        constructor.Return();

        MethodWriter restart = Define("Restart", BaseType, OverrideMethod);
        foreach (SequenceField parameter in Parameters)
        {
            restart.ReadSequenceField(parameter);
        }

        restart.NewObject(Constructor(external: false));
        restart.Return();

        MethodWriter create = Define("CreateEnumerator", EnumeratorOf(_item), OverrideMethod);
        create.LoadReceiver();
        create.Return();

        MoveNext = Define("MoveNext", ClrType.AgniBool, InterfaceMethod);

        CurrentGetter = Define("get_Current", _item, InterfaceMethod | MethodAttributes.SpecialName);
        CurrentGetter.ReadSequenceField(Current);
        CurrentGetter.Return();

        ObjectCurrentGetter = Define("System.Collections.IEnumerator.get_Current", ClrType.AnyObject,
            (InterfaceMethod & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Private | MethodAttributes.SpecialName);
        ObjectCurrentGetter.ReadSequenceField(Current);
        if (_item.IsValueType || _item.Kind == ClrTypeKind.GenericMethodParameter)
        {
            ObjectCurrentGetter.Box(_item);
        }

        ObjectCurrentGetter.Return();

        MethodWriter reset = Define("Reset", ClrType.Void, InterfaceMethod);
        reset.NewObject(new MethodTarget(ClrType.Runtime("System", "NotSupportedException"), ".ctor", false, ClrType.Void, []));
        reset.Emit(ILOpCode.Throw);

        Define("Dispose", ClrType.Void, InterfaceMethod).Return();
    }

    public ClassWriter Enclosing { get; }

    public IReadOnlyList<string> TypeParameters { get; }

    public IReadOnlyList<ClrType?> ParameterLimits { get; }

    public string Name => _definition.Name;

    public string Key => _definition.Key;

    public ClrType OpenType => TypeParameters.Count == 0 ? _definition
        : ClrType.GenericInstance(_definition, [.. Enumerable.Range(0, TypeParameters.Count).Select(ClrType.TypeParameter)]);

    public ClrType BaseType => RuntimeData.Generic("AgniSequence", _item);

    public ClrType EnumeratorType => EnumeratorOf(_item);

    public MethodWriter MoveNext { get; }

    public MethodWriter CurrentGetter { get; }

    public MethodWriter ObjectCurrentGetter { get; }

    public SequenceField State { get; }

    public SequenceField Current { get; }

    public IReadOnlyList<SequenceField> Parameters { get; }

    public List<CodeLabel> Resumes { get; } = [];

    public List<MethodWriter> Methods { get; } = [];

    public IEnumerable<SequenceField> Fields => Parameters.Concat([State, Current]).Concat(_savedLocals.Values);

    public static ClrType EnumeratorOf(ClrType item) =>
        ClrType.GenericInstance(ClrType.Runtime("System.Collections.Generic", "IEnumerator`1"), [item]);

    public static MethodTarget ObjectCurrent => new(Enumerator, "get_Current", false, ClrType.AnyObject, []);

    public MethodTarget Constructor(bool external)
    {
        if (TypeParameters.Count == 0)
        {
            return new MethodTarget(_definition, ".ctor", false, ClrType.Void, [.. Parameters.Select(static p => p.Type)]);
        }

        ClrType owner = ClrType.GenericInstance(_definition, [.. Enumerable.Range(0, TypeParameters.Count)
            .Select(i => external ? ClrType.MethodParameter(i) : ClrType.TypeParameter(i))]);
        return new MethodTarget(owner, ".ctor", false, ClrType.Void, [.. Parameters.Select(static p => InstanceType(p.Type))]);
    }

    public static ClrType InstanceType(ClrType type) => type.Kind switch
    {
        ClrTypeKind.GenericMethodParameter => ClrType.TypeParameter(type.Position),
        ClrTypeKind.GenericInstance => ClrType.GenericInstance(type.Element!, [.. type.Arguments.Select(InstanceType)]),
        ClrTypeKind.Array => ClrType.ArrayOf(InstanceType(type.Element!)),
        ClrTypeKind.ByReference => ClrType.ByReference(InstanceType(type.Element!)),
        _ => type,
    };

    private MethodWriter Define(string name, ClrType result, MethodAttributes attributes, NamedParameter[]? parameters = null)
    {
        var method = new MethodWriter(Enclosing, name, result, parameters ?? [], isRuntimeAsync: false)
        {
            Sequence = this,
            SequenceAttributes = attributes,
        };
        Methods.Add(method);
        return method;
    }

    public void FindLiveLocals()
    {
        IReadOnlyList<Instruction> instructions = MoveNext.Instructions;
        var labels = new Dictionary<CodeLabel, int>();
        for (int i = 0; i < instructions.Count; i++)
        {
            if (instructions[i] is MarkInstruction mark)
            {
                labels.Add(mark.Label, i);
            }
        }

        HashSet<int>[] live = [.. instructions.Select(static _ => new HashSet<int>())];
        bool changed;
        do
        {
            changed = false;
            for (int i = instructions.Count - 1; i >= 0; i--)
            {
                Instruction instruction = instructions[i];
                HashSet<int> incoming = live[i];
                int previousCount = incoming.Count;
                switch (instruction)
                {
                    case PlainInstruction { Operation: ILOpCode.Ret or ILOpCode.Throw }:
                        break;
                    case BranchInstruction branch:
                        incoming.UnionWith(live[labels[branch.Target]]);
                        if (branch.Operation != ILOpCode.Br)
                        {
                            incoming.UnionWith(live[i + 1]);
                        }

                        break;
                    case SequenceSwitchInstruction dispatch:
                        foreach (CodeLabel target in dispatch.Targets)
                        {
                            incoming.UnionWith(live[labels[target]]);
                        }

                        incoming.UnionWith(live[i + 1]);
                        break;
                    case SequenceLocalsInstruction { Restore: false } spill:
                        incoming.UnionWith(live[labels[spill.Resume]]);
                        break;
                    case LocalInstruction { Access: LocalAccess.Store } store:
                        incoming.UnionWith(live[i + 1].Where(index => index != store.Index));
                        break;
                    case LocalInstruction local:
                        incoming.Add(local.Index);
                        incoming.UnionWith(live[i + 1]);
                        break;
                    default:
                        incoming.UnionWith(live[i + 1]);
                        break;
                }

                changed |= incoming.Count != previousCount;
            }
        }
        while (changed);

        foreach (CodeLabel resume in Resumes)
        {
            LocalSlot[] locals = [.. live[labels[resume]].Order().Select(index => MoveNext.Locals[index])];
            _liveAtResume.Add(resume, locals);
            foreach (LocalSlot local in locals)
            {
                if (!_savedLocals.ContainsKey(local))
                {
                    _savedLocals.Add(local, new SequenceField("$local$" + local.Index.ToString(CultureInfo.InvariantCulture), local.Type));
                }
            }
        }
    }

    public IEnumerable<(LocalSlot Local, SequenceField Field)> SavedAt(CodeLabel resume) =>
        _liveAtResume[resume].Select(local => (local, _savedLocals[local]));
}

internal sealed record SequenceFieldInstruction(SequenceField Field, bool Store) : Instruction;

internal sealed record SequenceLocalsInstruction(CodeLabel Resume, bool Restore) : Instruction;

internal sealed record SequenceSwitchInstruction(IReadOnlyList<CodeLabel> Targets) : Instruction;

public sealed partial class MethodWriter
{
    internal SequenceWriter? Sequence { get; init; }

    internal MethodAttributes SequenceAttributes { get; init; }

    internal void LoadReceiver()
    {
        Track(0, 1);
        _instructions.Add(new ArgumentInstruction(0, Store: false));
    }

    internal void LoadSequenceParameter(int index)
    {
        CheckArgument(index);
        Track(0, 1);
        _instructions.Add(new ArgumentInstruction(index + 1, Store: false));
    }

    internal void CallSequenceBaseConstructor(ClrType type)
    {
        Track(1, 0);
        _instructions.Add(new CallExternalInstruction(ILOpCode.Call, new MethodTarget(type, ".ctor", false, ClrType.Void, [])));
    }

    internal void ReadSequenceField(SequenceField field)
    {
        LoadReceiver();
        Track(1, 1);
        _instructions.Add(new SequenceFieldInstruction(field, Store: false));
    }

    internal void WriteSequenceField(SequenceField field)
    {
        Track(2, 0);
        _instructions.Add(new SequenceFieldInstruction(field, Store: true));
    }

    internal void SpillSequenceLocals(CodeLabel resume) => _instructions.Add(new SequenceLocalsInstruction(resume, Restore: false));

    internal void RestoreSequenceLocals(CodeLabel resume) => _instructions.Add(new SequenceLocalsInstruction(resume, Restore: true));

    internal void Switch(IReadOnlyList<CodeLabel> targets)
    {
        Track(1, 0);
        foreach (CodeLabel target in targets)
        {
            CheckOwned(target);
            if (target.Depth != _depth)
            {
                throw new InvalidOperationException("The sequence dispatch and its target must have the same stack depth.");
            }
        }

        _instructions.Add(new SequenceSwitchInstruction(targets));
    }
}

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<SequenceField, FieldDefinitionHandle> _sequenceFields = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SequenceField, MemberReferenceHandle> _genericSequenceFields = new(ReferenceEqualityComparer.Instance);
    private bool _sequenceInstance;

    private void PlanSequences()
    {
        foreach (SequenceWriter sequence in _program.Sequences)
        {
            _dataTypeRows.Add(sequence.Key, MetadataTokens.TypeDefinitionHandle(_nextTypeRow++));
            foreach (SequenceField field in sequence.Fields)
            {
                _sequenceFields.Add(field, MetadataTokens.FieldDefinitionHandle(_nextFieldRow++));
            }

            foreach (MethodWriter method in sequence.Methods)
            {
                _ownMethods.Add(method, MetadataTokens.MethodDefinitionHandle(_nextMethodRow++));
            }
        }
    }

    private void EmitSequences(ImportScopeHandle rootScope, ref int parameterRow, ref int localVariableRow)
    {
        foreach (SequenceWriter sequence in _program.Sequences)
        {
            _sequenceInstance = true;
            TypeDefinitionHandle row = _metadata.AddTypeDefinition(
                TypeAttributes.NestedPrivate | TypeAttributes.Sealed | TypeAttributes.Class,
                default, _metadata.GetOrAddString(sequence.Name), TypeHandle(sequence.BaseType),
                _sequenceFields[sequence.Fields.First()], _ownMethods[sequence.Methods[0]]);
            _metadata.AddNestedType(row, MetadataTokens.TypeDefinitionHandle(_program.Classes.ToList().IndexOf(sequence.Enclosing) + 2));
            _metadata.AddInterfaceImplementation(row, TypeHandle(sequence.EnumeratorType));
            _metadata.AddMethodImplementation(row, _ownMethods[sequence.ObjectCurrentGetter], MemberReference(SequenceWriter.ObjectCurrent));

            for (int i = 0; i < sequence.TypeParameters.Count; i++)
            {
                AddGenericParameter(row, sequence.TypeParameters[i], i, sequence.ParameterLimits[i]);
            }

            foreach (SequenceField field in sequence.Fields)
            {
                var signature = new BlobBuilder();
                EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
                FieldAttributes attributes = FieldAttributes.Private;
                if (sequence.Parameters.Contains(field))
                {
                    attributes |= FieldAttributes.InitOnly;
                }

                _metadata.AddFieldDefinition(attributes, _metadata.GetOrAddString(field.Name), _metadata.GetOrAddBlob(signature));
            }

            foreach (MethodWriter method in sequence.Methods)
            {
                EmitMethod(method, rootScope, ref parameterRow, ref localVariableRow);
            }

            var propertySignature = new BlobBuilder();
            new BlobEncoder(propertySignature).PropertySignature(isInstanceProperty: true)
                .Parameters(0, out ReturnTypeEncoder result, out _);
            EncodeReturn(result, sequence.Current.Type);
            PropertyDefinitionHandle property = _metadata.AddProperty(PropertyAttributes.None,
                _metadata.GetOrAddString("Current"), _metadata.GetOrAddBlob(propertySignature));
            _metadata.AddPropertyMap(row, property);
            _metadata.AddMethodSemantics(property, MethodSemanticsAttributes.Getter, _ownMethods[sequence.CurrentGetter]);
            _sequenceInstance = false;
        }
    }

    private EntityHandle SequenceFieldHandle(SequenceWriter sequence, SequenceField field)
    {
        if (sequence.TypeParameters.Count == 0)
        {
            return _sequenceFields[field];
        }

        if (!_genericSequenceFields.TryGetValue(field, out MemberReferenceHandle handle))
        {
            var signature = new BlobBuilder();
            EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
            handle = _metadata.AddMemberReference(TypeHandle(sequence.OpenType),
                _metadata.GetOrAddString(field.Name), _metadata.GetOrAddBlob(signature));
            _genericSequenceFields.Add(field, handle);
        }

        return handle;
    }

    private bool EncodeSequenceInstruction(MethodWriter method, Instruction instruction, InstructionEncoder encoder, Func<CodeLabel, LabelHandle> labelFor)
    {
        switch (instruction)
        {
            case SequenceFieldInstruction field:
                encoder.OpCode(field.Store ? ILOpCode.Stfld : ILOpCode.Ldfld);
                encoder.Token(SequenceFieldHandle(method.Sequence!, field.Field));
                return true;
            case SequenceLocalsInstruction locals:
                foreach ((LocalSlot local, SequenceField field) in method.Sequence!.SavedAt(locals.Resume))
                {
                    encoder.LoadArgument(0);
                    if (locals.Restore)
                    {
                        encoder.OpCode(ILOpCode.Ldfld);
                        encoder.Token(SequenceFieldHandle(method.Sequence!, field));
                        encoder.StoreLocal(local.Index);
                    }
                    else
                    {
                        encoder.LoadLocal(local.Index);
                        encoder.OpCode(ILOpCode.Stfld);
                        encoder.Token(SequenceFieldHandle(method.Sequence!, field));
                    }
                }

                return true;
            case SequenceSwitchInstruction dispatch:
                SwitchInstructionEncoder choices = encoder.Switch(dispatch.Targets.Count);
                foreach (CodeLabel target in dispatch.Targets)
                {
                    choices.Branch(labelFor(target));
                }

                return true;
            default:
                return false;
        }
    }
}
