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
            }
        }

        _nextTypeRow = typeRow;
        _nextMethodRow = methodRow;
        _nextFieldRow = fieldRow;
    }

    private EntityHandle DataTypeHandle(string key) =>
        _dataTypeRows.TryGetValue(key, out TypeDefinitionHandle handle)
            ? handle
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
                    _metadata.GetOrAddString(type.Name),
                    objectType,
                    MetadataTokens.FieldDefinitionHandle(fieldRow),
                    baseConstructor);
                _metadata.AddInterfaceImplementation(self, TypeHandle(ClrType.Runtime("Agni.Runtime", "IAgniData")));
                _metadata.AddNestedType(self, enclosing);
                EmitConstructor([], objectConstructor, MethodAttributes.Assembly, ref parameterRow);
                foreach (DataCaseWriter made in type.Cases)
                {
                    TypeDefinitionHandle caseRow = _dataTypeRows[made.Type.Key];
                    EmitCase(made, self, baseConstructor, ref fieldRow, ref parameterRow);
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
            _metadata.GetOrAddString(made.Name),
            baseType,
            MetadataTokens.FieldDefinitionHandle(fieldRow),
            _constructorRows[made]);
        _metadata.AddInterfaceImplementation(row, TypeHandle(ClrType.Runtime("Agni.Runtime", "IAgniData")));
        foreach (NamedParameter field in made.Fields)
        {
            var signature = new BlobBuilder();
            EncodeType(new BlobEncoder(signature).Field().Type(), field.Type);
            _metadata.AddFieldDefinition(
                FieldAttributes.Public | FieldAttributes.InitOnly,
                _metadata.GetOrAddString(field.Name),
                _metadata.GetOrAddBlob(signature));
            fieldRow++;
        }

        EmitConstructor(made.Fields, baseConstructor, MethodAttributes.Public, ref parameterRow, made);
    }

    private void EmitConstructor(IReadOnlyList<NamedParameter> fields, EntityHandle baseConstructor, MethodAttributes access, ref int parameterRow, DataCaseWriter? made = null)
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
            encoder.Token(_fieldRows[(made!, i)]);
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
        _pdb.AddMethodDebugInformation(default, default);
    }

    private MemberReferenceHandle ConstructorReference(EntityHandle type)
    {
        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(0, out ReturnTypeEncoder returns, out _);
        returns.Void();
        return _metadata.AddMemberReference(type, _metadata.GetOrAddString(".ctor"), _metadata.GetOrAddBlob(signature));
    }

    private bool EncodeDataInstruction(Instruction instruction, InstructionEncoder encoder)
    {
        switch (instruction)
        {
            case NewDataInstruction { Case.IsRuntime: true } made:
                encoder.OpCode(ILOpCode.Newobj);
                encoder.Token(MemberReference(made.Case.Constructor!));
                return true;
            case NewDataInstruction made:
                encoder.OpCode(ILOpCode.Newobj);
                encoder.Token(_constructorRows[made.Case]);
                return true;
            case IsCaseInstruction test:
                encoder.OpCode(ILOpCode.Isinst);
                encoder.Token(test.Case.IsRuntime ? TypeHandle(test.Case.Type) : DataTypeHandle(test.Case.Type.Key));
                return true;
            case CastCaseInstruction cast:
                encoder.OpCode(ILOpCode.Castclass);
                encoder.Token(cast.Case.IsRuntime ? TypeHandle(cast.Case.Type) : DataTypeHandle(cast.Case.Type.Key));
                return true;
            case LoadFieldInstruction { Case.IsRuntime: true } read:
                encoder.OpCode(ILOpCode.Callvirt);
                encoder.Token(MemberReference(read.Case.Getters[read.Field]));
                return true;
            case LoadFieldInstruction read:
                encoder.OpCode(ILOpCode.Ldfld);
                encoder.Token(_fieldRows[(read.Case, read.Field)]);
                return true;
            default:
                return false;
        }
    }
}
