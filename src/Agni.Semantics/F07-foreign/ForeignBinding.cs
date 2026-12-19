using Agni.Diagnostics;

namespace Agni.Semantics;

public enum ForeignReturnForm
{
    Plain,

    MayBeAbsent,

    Result,

    ResultMayBeAbsent,
}

public sealed record ForeignBinding(
    string TypeName,
    string MemberName,
    string? LibraryName,
    IReadOnlyList<AgniType> ParameterTypes,
    AgniType ReturnType,
    ForeignReturnForm ReturnForm,
    bool IsComparedWithDotnet,
    TextSpan Span)
{
    public bool NeedsAbsentValues => ReturnForm is ForeignReturnForm.MayBeAbsent or ForeignReturnForm.ResultMayBeAbsent;

    public bool NeedsFailureValues => ReturnForm is ForeignReturnForm.Result or ForeignReturnForm.ResultMayBeAbsent;

    public bool CanRunBeforeF10 => ReturnForm == ForeignReturnForm.Plain;

    public bool ChecksAbsentResult => ReturnForm == ForeignReturnForm.Plain && ReturnType.Kind == TypeKind.Text;

    public string FullMemberName => TypeName + "." + MemberName;

    public string Describe() =>
        FullMemberName + "(" + string.Join(", ", ParameterTypes.Select(t => ForeignTypes.ClrName(t) ?? t.Name)) + ")";

    public bool Equals(ForeignBinding? other) =>
        other is not null
        && string.Equals(Describe(), other.Describe(), StringComparison.Ordinal)
        && ReturnType == other.ReturnType
        && ReturnForm == other.ReturnForm
        && string.Equals(LibraryName, other.LibraryName, StringComparison.Ordinal)
        && IsComparedWithDotnet == other.IsComparedWithDotnet
        && Span == other.Span;

    public override int GetHashCode() => HashCode.Combine(Describe(), ReturnType.Name, ReturnForm, Span);

    public override string ToString() => Describe();
}
