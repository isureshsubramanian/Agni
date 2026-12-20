using System.Reflection;
using System.Reflection.Metadata;

namespace Agni.Emit;

public sealed partial class ReferenceCatalog
{
    public Outcome<MethodTarget> FindGenericMethod(ClrType owner, string name, IReadOnlyList<ClrType> typeArguments, IReadOnlyList<ClrType> openParameters)
    {
        ArgumentNullException.ThrowIfNull(owner);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(typeArguments);
        ArgumentNullException.ThrowIfNull(openParameters);
        string wanted = owner.Key + "." + name + "<" + typeArguments.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) + ">(" + string.Join(", ", openParameters.Select(static p => p.Key)) + ")";
        if (typeArguments.Count == 0 || owner.Kind != ClrTypeKind.Named || !_types.TryGetValue(owner.Key, out TypeEntry? entry))
        {
            return Outcome.Failed<MethodTarget>("The generic method " + wanted + " cannot be looked up: its type is not a plain type of the reference libraries.");
        }

        MetadataReader reader = entry.File.Reader;
        var decoder = new SignatureDecoderProvider(this);
        foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(entry.Handle).GetMethods())
        {
            MethodDefinition method = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(method.Name, name)
                || (method.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public
                || (method.Attributes & MethodAttributes.Static) == 0)
            {
                continue;
            }

            MethodSignature<ClrType> signature = method.DecodeSignature(decoder, genericContext: null);
            if (signature.GenericParameterCount != typeArguments.Count
                || signature.ParameterTypes.Length != openParameters.Count
                || !signature.ReturnType.IsSupported
                || !signature.ParameterTypes.All(static p => p.IsSupported))
            {
                continue;
            }

            bool matches = true;
            for (int i = 0; i < openParameters.Count && matches; i++)
            {
                matches = signature.ParameterTypes[i].Equals(openParameters[i]);
            }

            if (matches)
            {
                return Outcome.Ok(new MethodTarget(owner, name, true, signature.ReturnType, [.. signature.ParameterTypes]) { TypeArguments = [.. typeArguments] });
            }
        }

        return Outcome.Failed<MethodTarget>("The generic method " + wanted + " was not found in " + entry.File.Identity + ".");
    }
}
