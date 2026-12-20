using System.Collections.Immutable;

namespace Agni.Metadata.Foreign;

internal sealed class NullabilityApplier
{
    private const byte Oblivious = 0;
    private const byte NotNullFlag = 1;
    private const byte MayBeNullFlag = 2;

    private readonly ImmutableArray<byte> _flags;
    private readonly bool _sameFlagEverywhere;
    private readonly bool _detailed;
    private int _next;

    private NullabilityApplier(ImmutableArray<byte> flags, bool detailed)
    {
        _flags = flags;
        _detailed = detailed;
        _sameFlagEverywhere = flags.Length == 1;
    }

    public static ForeignType Apply(ForeignType type, ImmutableArray<byte>? ownFlags, byte? contextFlag, bool detailed)
    {
        ImmutableArray<byte>? flags = ownFlags ?? (contextFlag is byte context ? [context] : null);
        return flags is ImmutableArray<byte> known && known.Length > 0
            ? new NullabilityApplier(known, detailed).Visit(type)
            : MarkValueTypesOnly(type);
    }

    private ForeignType Visit(ForeignType type) => type switch
    {
        PrimitiveType { IsVoid: true } => type,
        PrimitiveType primitive when primitive.IsValueType => type with { Nullability = Nullability.NotApplicable },
        PrimitiveType => type with { Nullability = Take() },
        NamedType { IsValueType: true } => type with { Nullability = Nullability.NotApplicable },
        NamedType => type with { Nullability = Take() },
        GenericInstanceType generic when generic.IsValueType => VisitValueType(generic),
        GenericInstanceType generic => VisitArguments(generic, Take()),
        ArrayType array => VisitArray(array),
        GenericParameterType => type with { Nullability = TypeParameterNullability(Take()) },
        ByRefType byRef => byRef with { Element = Visit(byRef.Element) },
        _ => type,
    };

    private static Nullability TypeParameterNullability(Nullability flag) =>
        flag == Nullability.NotNull ? Nullability.FollowsTypeArgument : flag;

    private ForeignType VisitArray(ArrayType array)
    {
        Nullability own = Take();
        return array with { Nullability = own, Element = Visit(array.Element) };
    }

    private GenericInstanceType VisitValueType(GenericInstanceType generic)
    {
        if (_detailed && !generic.IsNullableValueType)
        {
            Take();
        }

        return VisitArguments(generic, Nullability.NotApplicable);
    }

    private GenericInstanceType VisitArguments(GenericInstanceType generic, Nullability own)
    {
        ImmutableArray<ForeignType> arguments = [.. generic.Arguments.Select(Visit)];
        return generic with { Nullability = own, Arguments = arguments };
    }

    private Nullability Take()
    {
        int index = _sameFlagEverywhere ? 0 : _next++;
        if (index >= _flags.Length)
        {
            return Nullability.Unknown;
        }

        return _flags[index] switch
        {
            NotNullFlag => Nullability.NotNull,
            MayBeNullFlag => Nullability.MayBeNull,
            Oblivious => Nullability.Unknown,
            _ => Nullability.Unknown,
        };
    }

    private static ForeignType MarkValueTypesOnly(ForeignType type) => type switch
    {
        PrimitiveType { IsVoid: true } => type,
        PrimitiveType or NamedType when type.IsValueType => type with { Nullability = Nullability.NotApplicable },
        GenericInstanceType generic => generic with
        {
            Nullability = generic.IsValueType ? Nullability.NotApplicable : Nullability.Unknown,
            Arguments = [.. generic.Arguments.Select(MarkValueTypesOnly)],
        },
        ArrayType array => array with { Element = MarkValueTypesOnly(array.Element) },
        ByRefType byRef => byRef with { Element = MarkValueTypesOnly(byRef.Element) },
        _ => type,
    };
}
