using Agni.Diagnostics;

namespace Agni.Core;

public sealed record CoreForeignTarget(
    string TypeName,
    string MemberName,
    string? LibraryName,
    IReadOnlyList<CoreType> ParameterTypes,
    CoreType ReturnType,
    bool ChecksAbsentResult)
{
    public string FullMemberName => TypeName + "." + MemberName;

    public string Key => FullMemberName + "(" + string.Join(", ", ParameterTypes.Select(p => p.Name)) + ") -> " + ReturnType.Name;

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
