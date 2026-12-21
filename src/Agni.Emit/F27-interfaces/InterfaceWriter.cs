using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using Agni.Core;

namespace Agni.Emit;

internal sealed record InterfaceBridge(string Interface, CoreInterfaceMember Member, MethodWriter Target, bool ChangesReceiver)
{
    public MethodWriter? Checked { get; init; }
}

internal static class InterfaceWriter
{
    public static MethodTarget Target(string name, CoreInterfaceMember member) =>
        new(DataTypes.ClrTypeOf(name, 0), member.Name, false, CodeGenerator.ClrTypeOf(member.ReturnType),
            [.. member.Parameters.Select(CodeGenBody.ParameterType)]);

    public static void Define(ProgramWriter writer, CodeGenContext context)
    {
        CoreProgram program = context.Program;
        writer.Interfaces = [.. program.Interfaces.Where(i => !program.LibraryTypes.ContainsKey(i.Name))];
        foreach (var (record, interfaces) in program.ProvidedInterfaces)
        {
            if (program.LibraryTypes.ContainsKey(record))
            {
                continue;
            }

            DataTypeWriter data = context.Data[record];
            data.Interfaces = interfaces;
            data.RangeValidator = context.Methods.GetValueOrDefault(CoreDataNames.InterfaceRangeValidator(record));
        }

        foreach (var (key, implementation) in program.InterfaceImplementations)
        {
            if (program.LibraryTypes.ContainsKey(key.Record))
            {
                continue;
            }

            CoreInterface iface = program.Interfaces.Single(i => i.Name == key.Interface);
            CoreInterfaceMember member = iface.Members.Single(m => m.Name == key.Member);
            CoreFunction function = context.Program.FindFunction(implementation)!;
            bool changesReceiver = function.Parameters[0].Kind == CoreLocalKind.MutParameter;
            context.Data[key.Record].InterfaceBridges.Add(new InterfaceBridge(iface.Name, member, context.Methods[implementation], changesReceiver)
            {
                Checked = iface.IsPublic ? context.Entries.GetValueOrDefault(implementation) : null,
            });
        }
    }
}

public sealed partial class ProgramWriter
{
    internal IReadOnlyList<CoreInterface> Interfaces { get; set; } = [];
}

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<string, MethodDefinitionHandle> _interfaceStarts = new(StringComparer.Ordinal);
    private const MethodAttributes VirtualMember = MethodAttributes.Virtual | MethodAttributes.NewSlot | MethodAttributes.HideBySig;

    private void PlanInterfaces()
    {
        foreach (CoreInterface iface in _program.Interfaces)
        {
            ClrType type = DataTypes.ClrTypeOf(iface.Name, 0);
            _dataTypeRows.Add(type.Key, MetadataTokens.TypeDefinitionHandle(_nextTypeRow++));
            _interfaceStarts.Add(iface.Name, MetadataTokens.MethodDefinitionHandle(_nextMethodRow));
            _nextMethodRow += iface.Members.Count;
        }
    }

    private void EmitInterfaces(ref int parameterRow)
    {
        foreach (CoreInterface iface in _program.Interfaces)
        {
            _metadata.AddTypeDefinition(TypeAttributes.Interface | TypeAttributes.Abstract
                | (iface.IsPublic ? TypeAttributes.Public : TypeAttributes.NotPublic),
                _program.RootNamespace.Length == 0 ? default : _metadata.GetOrAddString(_program.RootNamespace), _metadata.GetOrAddString(iface.Name), default,
                MetadataTokens.FieldDefinitionHandle(_nextFieldRow), _interfaceStarts[iface.Name]);
            foreach (CoreInterfaceMember member in iface.Members)
            {
                EmitInterfaceMethod(iface.Name, member, member.Name, MethodAttributes.Public | MethodAttributes.Abstract | VirtualMember,
                    -1, ref parameterRow);
            }
        }
    }

    private void EmitInterfaceBridges(TypeDefinitionHandle record, DataCaseWriter made, ref int parameterRow)
    {
        foreach (string iface in made.Owner.Interfaces)
        {
            _metadata.AddInterfaceImplementation(record, TypeHandle(DataTypes.ClrTypeOf(iface, 0)));
        }

        foreach (InterfaceBridge bridge in made.Owner.InterfaceBridges)
        {
            int bodyOffset = EmitBridgeBody(made, bridge);
            MethodDefinitionHandle method = EmitInterfaceMethod(bridge.Interface, bridge.Member, bridge.Interface + "." + bridge.Member.Name,
                MethodAttributes.Private | MethodAttributes.Final | VirtualMember, bodyOffset, ref parameterRow);
            _metadata.AddMethodImplementation(record, method, MemberReference(InterfaceWriter.Target(bridge.Interface, bridge.Member)));
        }

        if (made.Owner.RangeValidator is { } validator)
        {
            EmitRangeValidator(record, made, validator, ref parameterRow);
        }
    }

    private void EmitRangeValidator(TypeDefinitionHandle record, DataCaseWriter made, MethodWriter validator, ref int parameterRow)
    {
        ClrType contract = ClrType.Runtime("Agni.Runtime", "IAgniRangeBoundary");
        const string name = "ValidateRanges";
        _metadata.AddInterfaceImplementation(record, TypeHandle(contract));
        var encoder = new InstructionEncoder(new BlobBuilder());
        encoder.LoadArgument(0);
        encoder.Call(RecordMethod(made, validator));
        encoder.OpCode(ILOpCode.Ret);
        int offset = _bodies.AddMethodBody(encoder, 1);
        var target = new MethodTarget(contract, name, false, ClrType.Void, []);
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(0, out ReturnTypeEncoder result, out _);
        result.Void();
        MethodDefinitionHandle method = _metadata.AddMethodDefinition(MethodAttributes.Private | MethodAttributes.Final | VirtualMember,
            MethodImplAttributes.IL, _metadata.GetOrAddString("$validateRanges"), _metadata.GetOrAddBlob(signature), offset,
            MetadataTokens.ParameterHandle(parameterRow));
        _pdb.AddMethodDebugInformation(default, default);
        _metadata.AddMethodImplementation(record, method, MemberReference(target));
    }

    private EntityHandle RecordMethod(DataCaseWriter made, MethodWriter method)
    {
        MethodDefinitionHandle target = _ownMethods[method];
        return made.OpenType.Kind == ClrTypeKind.GenericInstance ? MethodSpecification(target, made.OpenType.Arguments) : target;
    }

    private int EmitBridgeBody(DataCaseWriter made, InterfaceBridge bridge)
    {
        var encoder = new InstructionEncoder(new BlobBuilder(), new ControlFlowBuilder());
        StandaloneSignatureHandle locals = default;
        ClrType self = made.OpenType;
        if (bridge.ChangesReceiver)
        {
            var signature = new BlobBuilder();
            LocalVariablesEncoder variables = new BlobEncoder(signature).LocalVariableSignature(bridge.Target.ReturnType.IsVoid ? 1 : 2);
            EncodeType(variables.AddVariable().Type(false, false), self);
            if (!bridge.Target.ReturnType.IsVoid)
            {
                EncodeType(variables.AddVariable().Type(false, false), bridge.Target.ReturnType);
            }

            locals = _metadata.AddStandaloneSignature(_metadata.GetOrAddBlob(signature));
        }

        encoder.LoadArgument(0);
        encoder.Call(MemberReference(new MethodTarget(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"),
            "Validate", true, ClrType.Void, [ClrType.AnyObject])));
        if (bridge.Checked is { } entry)
        {
            LabelHandle external = encoder.DefineLabel();
            encoder.LoadArgument(0);
            encoder.Call(MemberReference(new MethodTarget(ClrType.Runtime("Agni.Runtime", "InterfaceBoundary"),
                "BridgeTrusted", true, ClrType.AgniBool, [ClrType.AnyObject])));
            encoder.Branch(ILOpCode.Brfalse, external);
            EmitBridgeCall(encoder, made, bridge, bridge.Target);
            encoder.MarkLabel(external);
            EmitBridgeCall(encoder, made, bridge, entry);
        }
        else
        {
            EmitBridgeCall(encoder, made, bridge, bridge.Target);
        }

        return _bodies.AddMethodBody(encoder, bridge.Target.Parameters.Count + 4, locals, MethodBodyAttributes.InitLocals);
    }

    private void EmitBridgeCall(InstructionEncoder encoder, DataCaseWriter made, InterfaceBridge bridge, MethodWriter target)
    {
        ClrType self = made.OpenType;
        if (bridge.ChangesReceiver)
        {
            encoder.LoadArgument(0);
            encoder.StoreLocal(0);
            encoder.LoadLocalAddress(0);
        }
        else
        {
            encoder.LoadArgument(0);
        }

        for (int i = 0; i < bridge.Member.Parameters.Count; i++)
        {
            encoder.LoadArgument(i + 1);
        }

        encoder.Call(RecordMethod(made, target));
        if (bridge.ChangesReceiver)
        {
            bool hasResult = !bridge.Target.ReturnType.IsVoid;
            if (hasResult)
            {
                encoder.StoreLocal(1);
            }

            for (int i = 0; i < made.Fields.Count; i++)
            {
                EntityHandle field = DataField(made, self, i);
                encoder.LoadArgument(0);
                encoder.LoadLocal(0);
                encoder.OpCode(ILOpCode.Ldfld);
                encoder.Token(field);
                encoder.OpCode(ILOpCode.Stfld);
                encoder.Token(field);
            }

            if (hasResult)
            {
                encoder.LoadLocal(1);
            }
        }

        encoder.OpCode(ILOpCode.Ret);
    }

    private MethodDefinitionHandle EmitInterfaceMethod(string iface, CoreInterfaceMember member, string name,
        MethodAttributes attributes, int bodyOffset, ref int parameterRow)
    {
        MethodTarget target = InterfaceWriter.Target(iface, member);
        var signature = new BlobBuilder();
        new BlobEncoder(signature).MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(target.Parameters.Count, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        EncodeReturn(returns, target.ReturnType);
        ParameterHandle first = MetadataTokens.ParameterHandle(parameterRow);
        for (int i = 0; i < target.Parameters.Count; i++)
        {
            EncodeParameter(parameters.AddParameter(), target.Parameters[i]);
            _metadata.AddParameter(ParameterAttributes.None, _metadata.GetOrAddString(member.Parameters[i].Name), i + 1);
            parameterRow++;
        }

        _pdb.AddMethodDebugInformation(default, default);
        return _metadata.AddMethodDefinition(attributes, MethodImplAttributes.IL, _metadata.GetOrAddString(name),
            _metadata.GetOrAddBlob(signature), bodyOffset, first);
    }
}
