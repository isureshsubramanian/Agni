using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreDataOrigin
{
    Declared,

    Option,

    Result,

    ForeignError,
}

public static class CoreBuiltInData
{
    public const string OptionPrefix = "Option$";

    public const string ResultPrefix = "Result$";

    public const string ForeignErrorName = BuiltInTypes.ForeignErrorName;

    public const string ForeignErrorText = "a .NET method failed in ";

    public static CoreType ForeignErrorType { get; } = CoreType.Data(CoreTypeKind.Record, ForeignErrorName);

    public static CoreType OptionType(CoreType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return CoreType.Data(CoreTypeKind.Choice, OptionPrefix + element.Name, [element]);
    }

    public static CoreType ResultType(CoreType success, CoreType failure)
    {
        ArgumentNullException.ThrowIfNull(success);
        ArgumentNullException.ThrowIfNull(failure);
        return CoreType.Data(CoreTypeKind.Choice, ResultPrefix + success.Name + "$" + failure.Name, [success, failure]);
    }

    public static CoreDataType? Describe(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        TextSpan nowhere = default;
        switch (type.Kind)
        {
            case TypeKind.Option:
                CoreType element = CoreLowering.TypeOf(type.Element!);
                return new CoreDataType(
                    OptionType(element).Name,
                    IsChoice: true,
                    IsPublic: true,
                    [new CoreCase(BuiltInTypes.Some, 0, [new CoreField(BuiltInTypes.ValueField, element) { RangeType = type.Element!.Range?.Name, RangeShape = CoreLowering.RangeShapeOf(type.Element!) }]), new CoreCase(BuiltInTypes.None, 1, [])],
                    nowhere)
                { Origin = CoreDataOrigin.Option, TypeArguments = [element] };
            case TypeKind.Result:
                CoreType success = CoreLowering.TypeOf(type.Element!);
                CoreType failure = CoreLowering.TypeOf(type.Failure!);
                IReadOnlyList<CoreField> kept = success == CoreType.Nothing ? [] : [new CoreField(BuiltInTypes.ValueField, success) { RangeType = type.Element!.Range?.Name, RangeShape = CoreLowering.RangeShapeOf(type.Element!) }];
                return new CoreDataType(
                    ResultType(success, failure).Name,
                    IsChoice: true,
                    IsPublic: true,
                    [new CoreCase(BuiltInTypes.Ok, 0, kept), new CoreCase(BuiltInTypes.Err, 1, [new CoreField(BuiltInTypes.ErrorField, failure) { RangeType = type.Failure!.Range?.Name, RangeShape = CoreLowering.RangeShapeOf(type.Failure!) }])],
                    nowhere)
                { Origin = CoreDataOrigin.Result, TypeArguments = [success, failure] };
            case TypeKind.Record when ReferenceEquals(type, BuiltInTypes.ForeignError):
                return new CoreDataType(
                    ForeignErrorName,
                    IsChoice: false,
                    IsPublic: true,
                    [new CoreCase(ForeignErrorName, 0, [new CoreField("method", CoreType.Text), new CoreField("kind", CoreType.Text)])],
                    nowhere)
                { Origin = CoreDataOrigin.ForeignError };
            default:
                return null;
        }
    }

    public static bool IsOption(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == CoreTypeKind.Choice && type.Name.StartsWith(OptionPrefix, StringComparison.Ordinal);
    }

    public static bool IsResult(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == CoreTypeKind.Choice && type.Name.StartsWith(ResultPrefix, StringComparison.Ordinal);
    }

    public static IReadOnlyList<CoreDataType> InUse(CheckedFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        var found = new SortedDictionary<string, CoreDataType>(StringComparer.Ordinal);
        foreach (AgniType type in file.TypesInUse())
        {
            if (Describe(type) is { } data && !found.TryAdd(data.Name, data) && !SameRanges(found[data.Name], data))
            {
                found[data.Name] = WithoutRanges(data);
            }
        }

        return [.. found.Values];
    }

    private static bool SameRanges(CoreDataType first, CoreDataType second) =>
        first.Cases.Count == second.Cases.Count
        && first.Cases.Zip(second.Cases).All(static pair => pair.First.Fields.Count == pair.Second.Fields.Count
            && pair.First.Fields.Zip(pair.Second.Fields).All(static f => string.Equals(f.First.RangeType, f.Second.RangeType, StringComparison.Ordinal)
                && Equals(f.First.RangeShape, f.Second.RangeShape)));

    private static CoreDataType WithoutRanges(CoreDataType data) =>
        data with { Cases = [.. data.Cases.Select(static c => c with { Fields = [.. c.Fields.Select(static f => f with { RangeType = null, RangeShape = null })] })] };
}
