using System.Reflection.Metadata;
using Agni.Metadata;
using Agni.Metadata.Foreign;

namespace Agni.Semantics;

public sealed record ForeignValueType(AgniType? Type, bool MayBeAbsent, string DotnetName, bool Narrowed = false)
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
            TypeKind.Range => ClrName(type.Base!),
            _ => null,
        };
    }

    public static AgniType? FromPrimitive(PrimitiveTypeCode code) => code switch
    {
        PrimitiveTypeCode.Int64 => AgniType.IntType,
        PrimitiveTypeCode.Int32 or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.SByte or PrimitiveTypeCode.UInt16 or PrimitiveTypeCode.UInt32 => AgniType.IntType,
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
                return new ForeignValueType(agni, reference && type.Nullability != Nullability.NotNull, primitive.ClrName, primitive.Code is PrimitiveTypeCode.Int32 or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.SByte or PrimitiveTypeCode.UInt16 or PrimitiveTypeCode.UInt32);
            case GenericInstanceType { IsNullableValueType: true } nullable:
                ForeignValueType inner = Of(nullable.Arguments[0]);
                return inner with { MayBeAbsent = true, DotnetName = type.Describe() };
            default:
                return new ForeignValueType(null, !type.IsValueType, type.Describe());
        }
    }

    public static ParameterFit Fit(AgniType parameter, ForeignParameter dotnet)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(dotnet);
        if (dotnet.Passing != ParameterPassing.Value || dotnet.Type is not PrimitiveType primitive || primitive.Code == PrimitiveTypeCode.Void)
        {
            return ParameterFit.None;
        }

        if (FromPrimitive(primitive.Code) != parameter)
        {
            return ParameterFit.None;
        }

        return primitive.Code is PrimitiveTypeCode.Int32 or PrimitiveTypeCode.Int16 or PrimitiveTypeCode.SByte or PrimitiveTypeCode.UInt16 or PrimitiveTypeCode.UInt32 ? ParameterFit.Narrowed : ParameterFit.Exact;
    }

    internal static ParameterFit Fit(AgniType parameter, ForeignParameter dotnet, ReferenceSet references)
    {
        if (parameter.Kind != TypeKind.Function)
        {
            return Fit(parameter, dotnet);
        }

        NamedType? definition = dotnet.Type switch
        {
            NamedType named => named,
            GenericInstanceType generic => generic.Definition,
            _ => null,
        };
        if (dotnet.Passing != ParameterPassing.Value || definition is null
            || references.Resolve(definition.Assembly, TypeKey.Parse(definition.FullName)) is not { } location)
        {
            return ParameterFit.None;
        }

        ForeignTypeDefinition description = ForeignLookup.DescribeType(references, location, includeMembers: false);
        IReadOnlyList<ForeignType> arguments = dotnet.Type is GenericInstanceType instance ? instance.Arguments : [];
        if (description.Problem is not null || !description.IsDelegate || description.GenericParameters.Length != arguments.Count
            || ForeignLookup.FindMembers(references, location, "Invoke", detailed: true).Members
                is not [{ Kind: ForeignMemberKind.Method, IsStatic: false } invoke]
            || invoke.Parameters.Length != parameter.Parameters.Count)
        {
            return ParameterFit.None;
        }

        bool Matches(AgniType agni, ForeignType clr)
        {
            if (clr is GenericParameterType { BelongsToMethod: false } slot && (uint)slot.Index < (uint)arguments.Count)
            {
                clr = arguments[slot.Index];
            }

            return clr is PrimitiveType primitive && FromPrimitive(primitive.Code) == agni;
        }

        return invoke.Parameters.Select((p, i) => p.Passing == ParameterPassing.Value && Matches(parameter.Parameters[i], p.Type)).All(static fits => fits)
            && Matches(parameter.Element!, invoke.ReturnType)
            ? ParameterFit.Exact
            : ParameterFit.None;
    }

    public static bool EndsWithOptionalCancel(ForeignMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member.Parameters.Length > 0
            && member.Parameters[^1] is { IsOptional: true, IsParams: false, Passing: ParameterPassing.Value, Type: NamedType { FullName: "System.Threading.CancellationToken" } };
    }

    public static IReadOnlyList<ForeignParameter> Bound(ForeignMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return EndsWithOptionalCancel(member) ? [.. member.Parameters.Take(member.Parameters.Length - 1)] : member.Parameters;
    }

    public static bool CanBind(ForeignMember member)
    {
        ArgumentNullException.ThrowIfNull(member);
        return member.Kind == ForeignMemberKind.Method
            && member.IsStatic
            && member.GenericParameters.IsEmpty
            && Bound(member).All(p => p.Passing == ParameterPassing.Value && p.Type is PrimitiveType { Code: not PrimitiveTypeCode.Void } t && FromPrimitive(t.Code) is not null)
            && Of(ForeignWaits.Result(member.ReturnType)).HasAgniType;
    }
}

public enum ParameterFit
{
    None,

    Exact,

    Narrowed,
}
