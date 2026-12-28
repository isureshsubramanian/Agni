using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<string, TypeDefinitionHandle> _dataTypeRows = new(StringComparer.Ordinal);
    private readonly Dictionary<DataCaseWriter, MethodDefinitionHandle> _constructorRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<DataTypeWriter, MethodDefinitionHandle> _baseConstructorRows = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<(DataCaseWriter, int), FieldDefinitionHandle> _fieldRows = [];

    private void PlanData(int typeRow, int methodRow)
    {
        int fieldRow = 1;
        foreach (DataTypeWriter type in _program.DataTypes)
        {
            _dataTypeRows[type.Type.Key] = MetadataTokens.TypeDefinitionHandle(typeRow++);
            if (type.IsChoice)
            {
                _baseConstructorRows[type] = MetadataTokens.MethodDefinitionHandle(methodRow++);
            }

            foreach (DataCaseWriter made in type.Cases)
            {
                if (type.IsChoice)
                {
                    _dataTypeRows[made.Type.Key] = MetadataTokens.TypeDefinitionHandle(typeRow++);
                }

                for (int i = 0; i < made.Fields.Count; i++)
                {
                    _fieldRows[(made, i)] = MetadataTokens.FieldDefinitionHandle(fieldRow++);
                }

                _constructorRows[made] = MetadataTokens.MethodDefinitionHandle(methodRow++);
                methodRow += made.Owner.InterfaceBridges.Count + (made.Owner.RangeValidator is null ? 0 : 1);
            }
        }

        _nextTypeRow = typeRow;
        _nextMethodRow = methodRow;
        _nextFieldRow = fieldRow;
    }

    private EntityHandle DataTypeHandle(string key) =>
        _dataTypeRows.TryGetValue(key, out TypeDefinitionHandle handle)
            ? handle
            : _program.ExternalTypes.TryGetValue(key, out ClrType? external) ? TypeHandle(external)
            : throw new InvalidOperationException("The type " + key + " is not defined by this program.");

    private void EmitData(EntityHandle objectType, ref int parameterRow)
    {
        if (_program.DataTypes.Count == 0)
        {
            return;
        }

        MemberReferenceHandle objectConstructor = ConstructorReference(objectType);
        int fieldRow = 1;
        foreach (DataTypeWriter type in _program.DataTypes)
        {
            TypeDefinitionHandle enclosing = MetadataTokens.TypeDefinitionHandle(
                _program.Classes.ToList().IndexOf(type.Enclosing) + 2);
            TypeDefinitionHandle self = _dataTypeRows[type.Type.Key];
            if (type.IsChoice)
            {
                MethodDefinitionHandle baseConstructor = _baseConstructorRows[type];
                _metadata.AddTypeDefinition(
                    TypeAttributes.NestedPublic | TypeAttributes.Abstract | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
                    default,
                    _metadata.GetOrAddString(type.Type.Name),
                    objectType,
                    MetadataTokens.FieldDefinitionHandle(fieldRow),
                    baseConstructor);
                _metadata.AddInterfaceImplementation(self, AgniDataMarker());
                _metadata.AddNestedType(self, enclosing);
                AddDataParameters(self, type);
                EmitConstructor([], objectConstructor, MethodAttributes.Assembly, ref parameterRow, type.Enclosing.Document);
                ClrType baseClass = type.Parameters.Count == 0 ? type.Type
                    : ClrType.GenericInstance(type.Type, [.. Enumerable.Range(0, type.Parameters.Count).Select(ClrType.TypeParameter)]);
                EntityHandle baseType = TypeHandle(baseClass);
                EntityHandle baseCall = type.Parameters.Count == 0 ? baseConstructor : ConstructorReference(baseType);
                foreach (DataCaseWriter made in type.Cases)
                {
                    TypeDefinitionHandle caseRow = _dataTypeRows[made.Type.Key];
                    EmitCase(made, baseType, baseCall, ref fieldRow, ref parameterRow);
                    _metadata.AddNestedType(caseRow, self);
                }
            }
            else
            {
                EmitCase(type.Cases[0], objectType, objectConstructor, ref fieldRow, ref parameterRow);
                _metadata.AddNestedType(self, enclosing);
            }
        }
    }

    private void EmitCase(DataCaseWriter made, EntityHandle baseType, EntityHandle baseConstructor, ref int fieldRow, ref int parameterRow)
    {
        TypeDefinitionHandle row = _metadata.AddTypeDefinition(
            TypeAttributes.NestedPublic | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit | TypeAttributes.Class,
            default,
            _metadata.GetOrAddString(made.Type.Name),
            baseType,
            MetadataTokens.FieldDefinitionHandle(fieldRow),
            _constructorRows[made]);
        AddDataParameters(row, made.Owner);
        _metadata.AddInterfaceImplementation(row, AgniDataMarker());
        if (made.Owner.IsLibraryError)
        {
            _metadata.AddInterfaceImplementation(row, LibraryErrorMarker());
        }

        _metadata.AddInterfaceImplementation(row, TypeHandle(ClrType.GenericInstance(
            ClrType.Named("Agni.Runtime", "IAgniDataMetadata`1", RuntimeLibrary(), isValueType: false), [made.OpenType])));
        foreach (NamedParameter field in made.Fields)
        {
            var signature = new BlobBuilder();
            EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
            _metadata.AddFieldDefinition(
                made.Owner.HasMutatingInterfaceMember ? FieldAttributes.Public : FieldAttributes.Public | FieldAttributes.InitOnly,
                _metadata.GetOrAddString(field.Name),
                _metadata.GetOrAddBlob(signature));
            fieldRow++;
        }

        EmitConstructor(made.Fields, baseConstructor, MethodAttributes.Public, ref parameterRow, made.Owner.Enclosing.Document, made);
        EmitInterfaceBridges(row, made, ref parameterRow);
    }

    private void EmitConstructor(IReadOnlyList<NamedParameter> fields, EntityHandle baseConstructor, MethodAttributes access, ref int parameterRow, SourceDocument? document, DataCaseWriter? made = null)
    {
        var code = new BlobBuilder();
        var encoder = new InstructionEncoder(code);
        encoder.LoadArgument(0);
        encoder.Call(baseConstructor);
        for (int i = 0; i < fields.Count; i++)
        {
            encoder.LoadArgument(0);
            encoder.LoadArgument(i + 1);
            encoder.OpCode(ILOpCode.Stfld);
            encoder.Token(DataField(made!, made!.OpenType, i));
        }

        encoder.OpCode(ILOpCode.Ret);
        int bodyOffset = _bodies.AddMethodBody(encoder, 2, default, MethodBodyAttributes.None);

        ParameterHandle firstParameter = MetadataTokens.ParameterHandle(parameterRow);
        for (int i = 0; i < fields.Count; i++)
        {
            _metadata.AddParameter(ParameterAttributes.None, _metadata.GetOrAddString(fields[i].Name), i + 1);
            parameterRow++;
        }

        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(fields.Count, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        returns.Void();
        foreach (NamedParameter field in fields)
        {
            EncodeType(parameters.AddParameter().Type(), field.Type);
        }

        _metadata.AddMethodDefinition(
            access | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName,
            MethodImplAttributes.IL | MethodImplAttributes.Managed,
            _metadata.GetOrAddString(".ctor"),
            _metadata.GetOrAddBlob(signature),
            bodyOffset,
            firstParameter);
        _pdb.AddMethodDebugInformation(document is null ? default : MetadataTokens.DocumentHandle(document.Row), default);
    }

    private MemberReferenceHandle ConstructorReference(EntityHandle type, IReadOnlyList<NamedParameter>? fields = null)
    {
        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(fields?.Count ?? 0, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        returns.Void();
        foreach (NamedParameter field in fields ?? [])
        {
            EncodeType(parameters.AddParameter().Type(), field.Type);
        }

        return _metadata.AddMemberReference(type, _metadata.GetOrAddString(".ctor"), _metadata.GetOrAddBlob(signature));
    }

    private void AddDataParameters(TypeDefinitionHandle row, DataTypeWriter type)
    {
        for (int i = 0; i < type.Parameters.Count; i++)
        {
            AddGenericParameter(row, type.Parameters[i], i, type.ParameterLimits[i]);
        }
    }

    private EntityHandle DataField(DataCaseWriter made, ClrType holder, int index)
    {
        if (holder.Kind != ClrTypeKind.GenericInstance && !made.IsExternal)
        {
            return _fieldRows[(made, index)];
        }

        NamedParameter field = made.Fields[index];
        var signature = new BlobBuilder();
        EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
        return _metadata.AddMemberReference(TypeHandle(holder), _metadata.GetOrAddString(field.Name), _metadata.GetOrAddBlob(signature));
    }

    private bool EncodeDataInstruction(Instruction instruction, InstructionEncoder encoder)
    {
        switch (instruction)
        {
            case AgniCallerInstruction caller:
                EnsureRuntimeAccess();
                encoder.OpCode(ILOpCode.Ldtoken);
                encoder.Token(MetadataTokens.TypeDefinitionHandle(_program.Classes.ToList().IndexOf(caller.Caller) + 2));
                return true;
            case NewDataInstruction { Case.IsRuntime: true } made:
                encoder.OpCode(ILOpCode.Newobj);
                encoder.Token(MemberReference(made.Case.Constructor!));
                return true;
            case NewDataInstruction made:
                encoder.OpCode(ILOpCode.Newobj);
                encoder.Token(made.Case.Type.Kind == ClrTypeKind.GenericInstance || made.Case.IsExternal
                    ? ConstructorReference(TypeHandle(made.Case.Type), made.Case.Fields)
                    : _constructorRows[made.Case]);
                return true;
            case IsCaseInstruction test:
                encoder.OpCode(ILOpCode.Isinst);
                encoder.Token(TypeHandle(test.Case.Type));
                return true;
            case CastCaseInstruction cast:
                encoder.OpCode(ILOpCode.Castclass);
                encoder.Token(TypeHandle(cast.Case.Type));
                return true;
            case LoadFieldInstruction { Case.IsRuntime: true } read:
                encoder.OpCode(ILOpCode.Callvirt);
                encoder.Token(MemberReference(read.Case.Getters[read.Field]));
                return true;
            case LoadFieldInstruction read:
                encoder.OpCode(ILOpCode.Ldfld);
                encoder.Token(DataField(read.Case, read.Case.Type, read.Field));
                return true;
            default:
                return false;
        }
    }
}
