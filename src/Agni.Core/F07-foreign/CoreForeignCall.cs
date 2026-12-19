using Agni.Diagnostics;

namespace Agni.Core;

public sealed record CoreForeignTarget(
    string TypeName,
    string MemberName,
    string? LibraryName,
    IReadOnlyList<CoreType> ParameterTypes,
    CoreType ReturnType,
    bool ChecksAbsentResult,
    IReadOnlyList<bool>? NarrowedParameters = null,
    bool NarrowedReturn = false)
{
    public bool IsNarrowed(int parameter) => NarrowedParameters is not null && NarrowedParameters[parameter];

    public string FullMemberName => TypeName + "." + MemberName;

    public string Key =>
        FullMemberName + "(" + string.Join(", ", ParameterTypes.Select((p, i) => IsNarrowed(i) ? "Int32" : p.Name)) + ") -> " + (NarrowedReturn ? "Int32" : ReturnType.Name);

    public bool Equals(CoreForeignTarget? other) =>
        other is not null
        && string.Equals(Key, other.Key, StringComparison.Ordinal)
        && string.Equals(LibraryName, other.LibraryName, StringComparison.Ordinal)
        && ChecksAbsentResult == other.ChecksAbsentResult;

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(Key);

    public override string ToString() => Key;
}

public sealed record CoreForeignCall(CoreForeignTarget Target, IReadOnlyList<CoreExpression> Arguments, CoreType Type, TextSpan Span)
    : CoreExpression(Type, Span);
