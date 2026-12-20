using System.Reflection.Metadata;
using Agni.Metadata.Foreign;

namespace Agni.Semantics;

public sealed record ForeignGenericBinding(
    ForeignMember Member,
    IReadOnlyList<AgniType> OwnerArguments,
    IReadOnlyList<AgniType> MethodArguments,
    bool ReturnsArray)
{
    internal static bool IsArgument(AgniType type) =>
        type.Kind == TypeKind.TypeParameter || ArgumentType(type) is not null;

    public static PrimitiveType? ArgumentType(AgniType type)
    {
        PrimitiveTypeCode? code = type.Kind switch
        {
            TypeKind.IntType => PrimitiveTypeCode.Int64,
            TypeKind.FloatType => PrimitiveTypeCode.Double,
            TypeKind.Bool => PrimitiveTypeCode.Boolean,
            TypeKind.Text => PrimitiveTypeCode.String,
            TypeKind.Byte => PrimitiveTypeCode.Byte,
            TypeKind.Record or TypeKind.Choice when CollectionTypes.CanPassAsForeignObject(type) => PrimitiveTypeCode.Object,
            _ => null,
        };
        return code is { } primitive ? new PrimitiveType(primitive) : null;
    }

    public ForeignGenericBinding Close(IReadOnlyList<AgniType> parameters, IReadOnlyList<AgniType> arguments) =>
        this with
        {
            OwnerArguments = [.. OwnerArguments.Select(t => Instantiate(t, parameters, arguments))],
            MethodArguments = [.. MethodArguments.Select(t => Instantiate(t, parameters, arguments))],
        };

    public static AgniType Instantiate(AgniType type, IReadOnlyList<AgniType> parameters, IReadOnlyList<AgniType> arguments) =>
        GenericData.Replace(type, parameter =>
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                if (parameters[i] == parameter)
                {
                    return arguments[i];
                }
            }

            return parameter;
        });
}
