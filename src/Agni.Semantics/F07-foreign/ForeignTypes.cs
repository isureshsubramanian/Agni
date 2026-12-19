using System.Reflection.Metadata;
using Agni.Metadata.Foreign;

namespace Agni.Semantics;

public sealed record ForeignValueType(AgniType? Type, bool MayBeAbsent, string DotnetName)
{
    public bool HasAgniType => Type is not null;
}

public static class ForeignTypes
{
    public static string? ClrName(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind switch
        {
            TypeKind.IntType => "System.Int64",
            TypeKind.FloatType => "System.Double",
            TypeKind.Bool => "System.Boolean",
            TypeKind.Text => "System.String",
            TypeKind.Byte => "System.Byte",
            TypeKind.Nothing => "System.Void",
            _ => null,
        };
    }

    public static AgniType? FromPrimitive(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Int64 => AgniType.IntType,
        PrimitiveTypeCode.Double => AgniType.FloatType,
        PrimitiveTypeCode.Boolean => AgniType.Bool,
        PrimitiveTypeCode.String => AgniType.Text,
        PrimitiveTypeCode.Byte => AgniType.Byte,
        PrimitiveTypeCode.Void => AgniType.Nothing,
        _ => null,
    };

    public static ForeignValueType Of(ForeignType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        switch (type)
        {
            case PrimitiveType primitive:
                AgniType? agni = FromPrimitive(primitive.Code);
                bool reference = primitive.Code is PrimitiveTypeCode.String or PrimitiveTypeCode.Object;
                return new ForeignValueType(agni, reference && type.Nullability != Nullability.NotNull, primitive.ClrName);
            case GenericInstanceType { IsNullableValueType: true } nullable:
                ForeignValueType inner = Of(nullable.Arguments[0]);
                return inner with { MayBeAbsent = true, DotnetName = type.Describe() };
            default:
                return new ForeignValueType(null, !type.IsValueType, type.Describe());
        }
    }

    public static bool Accepts(AgniType parameter, ForeignParameter dotnet)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(dotnet);
        return dotnet.Passing == ParameterPassing.Value
            && dotnet.Type is PrimitiveType primitive
            && primitive.Code != PrimitiveTypeCode.Void
            && FromPrimitive(primitive.Code) == parameter;
    }

    public static bool CanBind(ForeignMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member.Kind == ForeignMemberKind.Method
            && member.IsStatic
            && member.GenericParameters.IsEmpty
            && member.Parameters.All(p => p.Passing == ParameterPassing.Value && p.Type is PrimitiveType { Code: not PrimitiveTypeCode.Void } t && FromPrimitive(t.Code) is not null)
            && Of(member.ReturnType).HasAgniType;
    }
}
