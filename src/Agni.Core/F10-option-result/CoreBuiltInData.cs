using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public enum CoreDataOrigin
{
    Declared,

    Option,

    Result,

    ForeignError,

    DatabaseError,

    Json,

    Settings,
}

public static partial class CoreBuiltInData
{
    public const string OptionPrefix = "Option$";

    public const string ResultPrefix = "Result$";

    public const string ForeignErrorName = BuiltInTypes.ForeignErrorName;

    public const string ForeignErrorText = "a .NET method failed in ";

    public static CoreType ForeignErrorType { get; } = CoreType.Data(CoreTypeKind.Record, ForeignErrorName);

    public static CoreType OptionType(CoreType element)
    {
        ArgumentNullException.ThrowIfNull(element);
        return OptionType(element, element.Name);
    }

    public static CoreType ResultType(CoreType success, CoreType failure)
    {
        ArgumentNullException.ThrowIfNull(success);
        ArgumentNullException.ThrowIfNull(failure);
        return ResultType(success, failure, success.Name, failure.Name);
    }

    internal static CoreType OptionType(CoreType element, string elementKey) =>
        CoreType.Data(CoreTypeKind.Choice, OptionPrefix + elementKey, [element]);

    internal static CoreType ResultType(CoreType success, CoreType failure, string successKey, string failureKey) =>
        CoreType.Data(CoreTypeKind.Choice, ResultPrefix + successKey + "$" + failureKey, [success, failure]);

    internal static CoreType OptionOf(AgniType element, CoreNames names) => OptionType(names.TypeOf(element), KeyOf(element, names));

    internal static CoreType ResultOf(AgniType success, AgniType failure, CoreNames names) =>
        ResultType(names.TypeOf(success), names.TypeOf(failure), KeyOf(success, names), KeyOf(failure, names));

    internal static string KeyOf(AgniType type, CoreNames names) => type.Kind switch
    {
        TypeKind.Range or TypeKind.CheckedText or TypeKind.Secret => names.Range(type)!,
        TypeKind.List => "List<" + KeyOf(type.Element!, names) + ">",
        TypeKind.Set => "Set<" + KeyOf(type.Element!, names) + ">",
        TypeKind.Seq => "Seq<" + KeyOf(type.Element!, names) + ">",
        TypeKind.Map => "Map<" + KeyOf(type.Key!, names) + ", " + KeyOf(type.Element!, names) + ">",
        _ => names.TypeOf(type).Name,
    };

    public static CoreDataType? Describe(AgniType type) => Describe(type, CoreNames.SingleFile);

    private static CoreDataType? Describe(AgniType type, CoreNames names)
    {
        ArgumentNullException.ThrowIfNull(type);
        TextSpan nowhere = default;
        switch (type.Kind)
        {
            case TypeKind.Option:
                CoreType element = names.TypeOf(type.Element!);
                return new CoreDataType(
                    OptionOf(type.Element!, names).Name,
                    IsChoice: true,
                    IsPublic: true,
                    [new CoreCase(BuiltInTypes.Some, 0, [new CoreField(BuiltInTypes.ValueField, element) { RangeType = names.Range(type.Element!), RangeShape = names.RangeShapeOf(type.Element!) }]), new CoreCase(BuiltInTypes.None, 1, [])],
                    nowhere)
                { Origin = CoreDataOrigin.Option, TypeArguments = [element] };
            case TypeKind.Result:
                CoreType success = names.TypeOf(type.Element!);
                CoreType failure = names.TypeOf(type.Failure!);
                IReadOnlyList<CoreField> kept = success == CoreType.Nothing ? [] : [new CoreField(BuiltInTypes.ValueField, success) { RangeType = names.Range(type.Element!), RangeShape = names.RangeShapeOf(type.Element!) }];
                return new CoreDataType(
                    ResultOf(type.Element!, type.Failure!, names).Name,
                    IsChoice: true,
                    IsPublic: true,
                    [new CoreCase(BuiltInTypes.Ok, 0, kept), new CoreCase(BuiltInTypes.Err, 1, [new CoreField(BuiltInTypes.ErrorField, failure) { RangeType = names.Range(type.Failure!), RangeShape = names.RangeShapeOf(type.Failure!) }])],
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
            case TypeKind.Record when IsDatabaseError(type):
                return DescribeDatabaseError();
            case TypeKind.Record when BuiltInTypes.IsJson(type):
                return DescribeJson(type, names);
            case TypeKind.Record when BuiltInTypes.IsSettingsError(type):
                return DescribeSettingsError();
            case TypeKind.Choice when BuiltInTypes.IsCallError(type):
                return DescribeCallError();
            case TypeKind.Record or TypeKind.Choice when BuiltInTypes.IsFileRouteType(type):
                return DescribeFileRouteType(type);
            case TypeKind.Record when BuiltInTypes.IsWebTestType(type):
                return DescribeWebTestType(type, names);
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
        return InUse([file], CoreNames.SingleFile);
    }

    internal static IReadOnlyList<CoreDataType> InUse(IEnumerable<CheckedFile> files, CoreNames names, CancellationToken cancellationToken = default)
    {
        var found = new SortedDictionary<string, CoreDataType>(StringComparer.Ordinal);
        foreach (AgniType type in files.SelectMany(file => file.TypesInUse()))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Describe(type, names) is { } data && !found.TryAdd(data.Name, data) && !SameRanges(found[data.Name], data))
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
