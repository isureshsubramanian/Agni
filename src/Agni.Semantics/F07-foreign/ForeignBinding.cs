using Agni.Metadata.Foreign;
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
    TextSpan Span,
    IReadOnlyList<bool>? NarrowedParameters = null,
    bool NarrowedReturn = false)
{
    public ForeignGenericBinding? Generic { get; init; }

    public string? ClrMemberName { get; init; }

    public bool IsInstance { get; init; }

    public ForeignWait Wait { get; init; }

    public IReadOnlyList<string>? ClrParameters { get; init; }

    public IReadOnlyList<ForeignType?>? DelegateParameters { get; init; }

    public string? ClrReturn { get; init; }

    public bool PassesNoCancel { get; init; }

    public bool NeedsAbsentValues => ReturnForm is ForeignReturnForm.MayBeAbsent or ForeignReturnForm.ResultMayBeAbsent;

    public bool NeedsFailureValues => ReturnForm is ForeignReturnForm.Result or ForeignReturnForm.ResultMayBeAbsent;

    public bool ChecksAbsentResult => ReturnForm is (ForeignReturnForm.Plain or ForeignReturnForm.Result) && ReturnType.Kind is TypeKind.Text or TypeKind.ForeignObject;

    public bool IsNarrowed(int parameter) => NarrowedParameters is not null && NarrowedParameters[parameter];

    public string FullMemberName => TypeName + "." + MemberName;

    public string Describe() =>
        FullMemberName + "(" + string.Join(", ", ParameterTypes.Select((t, i) => IsNarrowed(i) ? ClrParameters?[i] ?? "System.Int32" : ForeignTypes.ClrName(t) ?? t.Name)) + ")";

    public bool Equals(ForeignBinding? other) =>
        other is not null
        && string.Equals(Describe(), other.Describe(), StringComparison.Ordinal)
        && ReturnType == other.ReturnType
        && ReturnForm == other.ReturnForm
        && string.Equals(LibraryName, other.LibraryName, StringComparison.Ordinal)
        && IsComparedWithDotnet == other.IsComparedWithDotnet
        && ClrMemberName == other.ClrMemberName
        && IsInstance == other.IsInstance
        && ClrReturn == other.ClrReturn
        && NarrowedReturn == other.NarrowedReturn
        && Wait == other.Wait
        && PassesNoCancel == other.PassesNoCancel
        && Span == other.Span;

    public override int GetHashCode() => HashCode.Combine(Describe(), ReturnType.Name, ReturnForm, Span);

    public override string ToString() => Describe();
}
