using Agni.Metadata.Foreign;
using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreForeignShape
{
    Plain,

    MayBeAbsent,

    Result,

    ResultMayBeAbsent,
}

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
    public ForeignGenericBinding? Generic { get; init; }

    public string? ClrMemberName { get; init; }

    public bool IsInstance { get; init; }

    public bool IsConstructor => ClrMemberName == ".ctor";

    public CoreForeignShape Shape { get; init; } = CoreForeignShape.Plain;

    public CoreWait Wait { get; init; }

    public IReadOnlyList<string>? ClrParameters { get; init; }

    public IReadOnlyList<ForeignType?>? DelegateParameters { get; init; }

    public string? ClrReturn { get; init; }

    public IReadOnlyList<NamedType?>? ClrValueParameters { get; init; }

    public NamedType? ClrValueReturn { get; init; }

    public NamedType? ClrValueParameter(int parameter) => ClrValueParameters?[parameter];

    private static string SignatureName(NamedType? type, string fallback) =>
        type is null ? fallback : fallback + " [" + type.FullName + ", " + type.Assembly + "]";

    public bool PassesNoCancel { get; init; }

    public CoreType GivesBack => Shape switch
    {
        CoreForeignShape.Plain => ReturnType,
        CoreForeignShape.MayBeAbsent => CoreBuiltInData.OptionType(ReturnType),
        CoreForeignShape.Result => CoreBuiltInData.ResultType(ReturnType, CoreBuiltInData.ForeignErrorType),
        _ => CoreBuiltInData.ResultType(CoreBuiltInData.OptionType(ReturnType), CoreBuiltInData.ForeignErrorType),
    };

    public bool CatchesFailure => Shape is CoreForeignShape.Result or CoreForeignShape.ResultMayBeAbsent;

    public bool MayGiveAbsent => Shape is CoreForeignShape.MayBeAbsent or CoreForeignShape.ResultMayBeAbsent;

    public bool IsNarrowed(int parameter) => NarrowedParameters is not null && NarrowedParameters[parameter];

    public (long Min, long Max)? LimitsOf(int parameter) =>
        parameter < ParameterTypes.Count && IsNarrowed(parameter) ? Agni.Runtime.ForeignChecks.Bounds(ClrParameters?[parameter] ?? "System.Int32") : null;

    public ForeignType? DelegateParameter(int parameter) => DelegateParameters?[parameter];

    public string FullMemberName => TypeName + "." + MemberName;

    public string Key =>
        FullMemberName + (ClrMemberName is null ? string.Empty : " as " + ClrMemberName)
        + (Generic is { } generic ? "[" + string.Join(", ", generic.OwnerArguments) + "][" + string.Join(", ", generic.MethodArguments) + "]" : string.Empty)
        + (IsInstance ? " on receiver" : string.Empty)
        + "(" + string.Join(", ", ParameterTypes.Select((p, i) => IsNarrowed(i) ? ClrParameters?[i].Split('.')[^1] ?? "Int32" : DelegateParameter(i)?.Describe() ?? SignatureName(ClrValueParameter(i), p.Name))) + ") -> " + (NarrowedReturn ? ClrReturn?.Split('.')[^1] ?? "Int32" : SignatureName(ClrValueReturn, ReturnType.Name))
        + (Shape == CoreForeignShape.Plain ? string.Empty : " as " + Shape)
        + (Wait == CoreWait.None ? string.Empty : " after " + Wait)
        + (PassesNoCancel ? " without cancelling" : string.Empty);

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
