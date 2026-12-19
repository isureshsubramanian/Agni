using System.Collections.Immutable;
using System.Globalization;
using System.Reflection.Metadata;

namespace Agni.Metadata.Foreign;

public enum Nullability
{
    Unknown,
    NotNull,
    MayBeNull,
    NotApplicable,
    FollowsTypeArgument,
}

public enum NamedTypeKind
{
    Unknown,
    Class,
    ValueType,
}

public abstract record ForeignType
{
    public Nullability Nullability { get; init; } = Nullability.Unknown;

    public virtual bool IsUsable => true;

    public virtual bool IsValueType => false;

    protected abstract string DescribeWithoutNullability();

    public string Describe() =>
        Nullability == Nullability.MayBeNull ? DescribeWithoutNullability() + "?" : DescribeWithoutNullability();

    public sealed override string ToString() => Describe();
}

public sealed record PrimitiveType(PrimitiveTypeCode Code) : ForeignType
{
    public string ClrName => "System." + Code;

    public override bool IsValueType => Code is not (PrimitiveTypeCode.String or PrimitiveTypeCode.Object or PrimitiveTypeCode.Void);

    public bool IsVoid => Code == PrimitiveTypeCode.Void;

    protected override string DescribeWithoutNullability() => ClrName;
}

public sealed record NamedType(string Namespace, string Name, string Assembly, NamedTypeKind Kind) : ForeignType
{
    public string FullName => Namespace.Length == 0 ? Name : Namespace + "." + Name;

    public override bool IsValueType => Kind == NamedTypeKind.ValueType;

    public int GenericArity
    {
        get
        {
            int tick = Name.LastIndexOf('`');
            return tick >= 0 && int.TryParse(Name.AsSpan(tick + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int arity) ? arity : 0;
        }
    }

    public string FullNameWithoutArity
    {
        get
        {
            string[] parts = FullName.Split('+');
            return string.Join("+", parts.Select(Agni.Metadata.ReferenceSet.WithoutGenericArity));
        }
    }

    protected override string DescribeWithoutNullability() => FullNameWithoutArity;
}

public sealed record ArrayType(ForeignType Element, int Rank, bool IsSingleDimensionZeroBased) : ForeignType
{
    public override bool IsUsable => Element.IsUsable;

    protected override string DescribeWithoutNullability() =>
        Element.Describe() + "[" + (IsSingleDimensionZeroBased ? string.Empty : new string(',', Rank - 1)) + "]";
}

public sealed record GenericInstanceType(NamedType Definition, ImmutableArray<ForeignType> Arguments) : ForeignType
{
    public bool IsNullableValueType =>
        Definition.FullName == "System.Nullable`1" && Arguments.Length == 1;

    public override bool IsUsable => Arguments.All(static argument => argument.IsUsable);

    public override bool IsValueType => Definition.IsValueType;

    public bool Equals(GenericInstanceType? other) =>
        other is not null
        && Nullability == other.Nullability
        && Definition.Equals(other.Definition)
        && Arguments.SequenceEqual(other.Arguments);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Definition);
        foreach (ForeignType argument in Arguments)
        {
            hash.Add(argument);
        }

        return hash.ToHashCode();
    }

    protected override string DescribeWithoutNullability() =>
        IsNullableValueType
            ? Arguments[0].Describe() + "?"
            : Definition.FullNameWithoutArity + "<" + string.Join(", ", Arguments.Select(static a => a.Describe())) + ">";
}

public sealed record GenericParameterType(bool BelongsToMethod, int Index, string Name) : ForeignType
{
    protected override string DescribeWithoutNullability() => Name;
}

public sealed record ByRefType(ForeignType Element, bool IsReadOnly) : ForeignType
{
    public override bool IsUsable => Element.IsUsable;

    protected override string DescribeWithoutNullability() => (IsReadOnly ? "ref readonly " : "ref ") + Element.Describe();
}

public sealed record PointerType(ForeignType Element) : ForeignType
{
    public override bool IsUsable => false;

    public override bool IsValueType => true;

    protected override string DescribeWithoutNullability() => Element.Describe() + "*";
}

public sealed record FunctionPointerType(ForeignType ReturnType, ImmutableArray<ForeignType> ParameterTypes) : ForeignType
{
    public override bool IsUsable => false;

    public override bool IsValueType => true;

    public bool Equals(FunctionPointerType? other) =>
        other is not null
        && Nullability == other.Nullability
        && ReturnType.Equals(other.ReturnType)
        && ParameterTypes.SequenceEqual(other.ParameterTypes);

    public override int GetHashCode() => HashCode.Combine(ReturnType, ParameterTypes.Length);

    protected override string DescribeWithoutNullability() =>
        "delegate*<" + string.Join(", ", ParameterTypes.Append(ReturnType).Select(static t => t.Describe())) + ">";
}
