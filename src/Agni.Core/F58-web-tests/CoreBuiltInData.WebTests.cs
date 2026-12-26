using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreBuiltInData
{
    public const string WebTestPrefix = "Test$";

    internal static string? WebTestName(AgniType type) => BuiltInTypes.IsWebTestType(type) ? WebTestPrefix + type.Name : null;

    private static CoreDataType DescribeWebTestType(AgniType type, CoreNames names) =>
        new(
            WebTestName(type)!,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(type.Name, 0, [.. type.Data!.Cases[0].Fields.Select(field => new CoreField(field.Name, names.TypeOf(field.Type)))])],
            default);
}
