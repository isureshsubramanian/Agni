using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private readonly List<(ClrType Definition, TypeDefinitionHandle Row, MethodDefinitionHandle Constructor)> _ownDelegates = [];
    private readonly List<(EntityHandle Owner, string Name, int Index, ClrType? Limit)> _genericParameters = [];
    private int _nextTypeRow;
    private int _nextMethodRow;
    private int _nextFieldRow;

    private TypeDefinitionHandle OwnDelegateRow(ClrType definition)
    {
        TypeDefinitionHandle row = MetadataTokens.TypeDefinitionHandle(_nextTypeRow++);
        MethodDefinitionHandle constructor = MetadataTokens.MethodDefinitionHandle(_nextMethodRow);
        _nextMethodRow += 2;
        _ownDelegates.Add((definition, row, constructor));
        return row;
    }

    private void AddGenericParameter(EntityHandle owner, string name, int index, ClrType? limit = null) => _genericParameters.Add((owner, name, index, limit));

    private void EmitGenericParameters()
    {
        foreach ((EntityHandle owner, string name, int index, ClrType? limit) in _genericParameters.OrderBy(static p => CodedIndex.TypeOrMethodDef(p.Owner)).ThenBy(static p => p.Index))
        {
            EmitGenericParameter(owner, name, index, limit);
        }
    }

    private void EmitOwnDelegates(ref int parameterRow)
    {
        if (_ownDelegates.Count == 0)
        {
            return;
        }

        EntityHandle baseType = TypeReference("System.MulticastDelegate", "System", "MulticastDelegate");
        foreach ((ClrType definition, TypeDefinitionHandle row, MethodDefinitionHandle constructor) in _ownDelegates)
        {
            (bool action, int inputs) = OwnDelegates.Shape(definition);
            _metadata.AddTypeDefinition(
                TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
                _metadata.GetOrAddString(definition.Namespace),
                _metadata.GetOrAddString(definition.Name),
                baseType,
                MetadataTokens.FieldDefinitionHandle(_nextFieldRow),
                constructor);
            IReadOnlyList<string> names = OwnDelegates.ParameterNames(action, inputs);
            for (int i = 0; i < names.Count; i++)
            {
                AddGenericParameter(row, names[i], i);
            }

            ClrType owner = ClrType.GenericInstance(definition, [.. Enumerable.Range(0, names.Count).Select(ClrType.TypeParameter)]);
            EmitRuntimeMethod(OwnDelegates.Method(owner, ".ctor"), MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName, ["object", "method"], ref parameterRow);
            EmitRuntimeMethod(
                OwnDelegates.Method(owner, "Invoke"),
                MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.NewSlot | MethodAttributes.Virtual,
                [.. Enumerable.Range(1, inputs).Select(static i => "arg" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))],
                ref parameterRow);
        }
    }

    private void EmitRuntimeMethod(MethodTarget target, MethodAttributes attributes, IReadOnlyList<string> parameterNames, ref int parameterRow)
    {
        ParameterHandle firstParameter = MetadataTokens.ParameterHandle(parameterRow);
        for (int i = 0; i < parameterNames.Count; i++)
        {
            _metadata.AddParameter(ParameterAttributes.None, _metadata.GetOrAddString(parameterNames[i]), i + 1);
            parameterRow++;
        }

        var signature = new BlobBuilder();
        new BlobEncoder(signature)
            .MethodSignature(SignatureCallingConvention.Default, 0, isInstanceMethod: true)
            .Parameters(target.Parameters.Count, out ReturnTypeEncoder returns, out ParametersEncoder parameters);
        EncodeReturn(returns, target.ReturnType);
        foreach (ClrType parameter in target.Parameters)
        {
            EncodeParameter(parameters.AddParameter(), parameter);
        }

        _metadata.AddMethodDefinition(
            attributes,
            MethodImplAttributes.Runtime | MethodImplAttributes.Managed,
            _metadata.GetOrAddString(target.Name),
            _metadata.GetOrAddBlob(signature),
            -1,
            firstParameter);
        _pdb.AddMethodDebugInformation(default, default);
    }
}
