using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private readonly Dictionary<string, MethodSpecificationHandle> _externalSpecifications = new(StringComparer.Ordinal);

    private MethodSpecificationHandle MethodSpecification(MemberReferenceHandle method, IReadOnlyList<ClrType> typeArguments)
    {
        string key = MetadataTokens.GetRowNumber(method).ToString(System.Globalization.CultureInfo.InvariantCulture)
            + "<" + string.Join(",", typeArguments.Select(static t => t.Key)) + ">";
        if (_externalSpecifications.TryGetValue(key, out MethodSpecificationHandle existing))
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
        _externalSpecifications.Add(key, handle);
        return handle;
    }
}
