using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<string, MethodSpecificationHandle> _methodSpecifications = new(StringComparer.Ordinal);

    private void EmitGenericParameter(EntityHandle owner, string name, int index, ClrType? limit)
    {
        GenericParameterHandle parameter = _metadata.AddGenericParameter(owner, GenericParameterAttributes.None,
            _metadata.GetOrAddString(name), index);
        if (limit is not null)
        {
            _metadata.AddGenericParameterConstraint(parameter, TypeHandle(limit));
        }
    }

    private MethodSpecificationHandle MethodSpecification(MethodDefinitionHandle method, IReadOnlyList<ClrType> typeArguments)
    {
        string key = (_sequenceInstance ? "sequence:" : string.Empty) + MetadataTokens.GetRowNumber(method).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "<" + string.Join(",", typeArguments.Select(static t => t.Key)) + ">";
        if (_methodSpecifications.TryGetValue(key, out MethodSpecificationHandle existing))
        {
            return existing;
        }

        var blob = new BlobBuilder();
        GenericTypeArgumentsEncoder arguments = new BlobEncoder(blob).MethodSpecificationSignature(typeArguments.Count);
        foreach (ClrType argument in typeArguments)
        {
            EncodeType(arguments.AddArgument(), argument);
        }

        MethodSpecificationHandle handle = _metadata.AddMethodSpecification(method, _metadata.GetOrAddBlob(blob));
        _methodSpecifications.Add(key, handle);
        return handle;
    }
}
