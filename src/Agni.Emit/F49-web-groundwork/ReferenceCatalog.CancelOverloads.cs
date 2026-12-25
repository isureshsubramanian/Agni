using System.Reflection;
using System.Reflection.Metadata;

namespace Agni.Emit;

public sealed partial class ReferenceCatalog
{
    internal MethodTarget? FindCancelOverload(MethodTarget method, ClrType cancel, ClrType returnType)
    {
        ClrType definition = method.DeclaringType.Kind == ClrTypeKind.GenericInstance ? method.DeclaringType.Element! : method.DeclaringType;
        if (!_types.TryGetValue(definition.Key, out TypeEntry? entry))
        {
            return null;
        }

        MetadataReader reader = entry.File.Reader;
        var decoder = new SignatureDecoderProvider(this);
        foreach (MethodDefinitionHandle handle in reader.GetTypeDefinition(entry.Handle).GetMethods())
        {
            MethodDefinition other = reader.GetMethodDefinition(handle);
            if (!reader.StringComparer.Equals(other.Name, method.Name)
                || (other.Attributes & MethodAttributes.MemberAccessMask) != MethodAttributes.Public
                || ((other.Attributes & MethodAttributes.Static) != 0) != method.IsStatic)
            {
                continue;
            }

            MethodSignature<ClrType> signature = other.DecodeSignature(decoder, genericContext: null);
            if (signature.GenericParameterCount == method.TypeArguments.Count
                && signature.Header.CallingConvention is SignatureCallingConvention.Default
                && signature.ReturnType.Equals(returnType)
                && signature.ParameterTypes.SequenceEqual([.. method.Parameters, cancel]))
            {
                return new MethodTarget(method.DeclaringType, method.Name, method.IsStatic, returnType, [.. method.Parameters, cancel])
                {
                    TypeArguments = method.TypeArguments,
                };
            }
        }

        return null;
    }
}
