namespace Agni.Core;

public static class CoreWebTests
{
    public const string NotInterpreted = "The reference interpreter does not run the web program; 'agni test' runs web tests in the compiled test program.";

    public const string JsonBody = "json";

    public const string FormBody = "form";

    public const string NoBody = "";

    public const string UnwrittenBody = "unwritten";

    public static bool Has(CoreOperation operation) => operation is >= CoreOperation.WebTestServer and <= CoreOperation.WebTestProblem;

    public static bool HasEffect(CoreOperation operation) => operation is >= CoreOperation.WebTestServer and <= CoreOperation.WebTestSend;

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        CoreOperation.WebTestServer => -1,
        CoreOperation.WebTestVisitor or CoreOperation.WebTestSend => 5,
        CoreOperation.WebTestPretend => 3,
        CoreOperation.WebTestHeader => 2,
        _ => 1,
    };

    public static string Method(CoreOperation operation) => operation switch
    {
        CoreOperation.WebTestStatus => "StatusOf",
        CoreOperation.WebTestText => "TextOf",
        CoreOperation.WebTestHeaders => "HeadersOf",
        CoreOperation.WebTestHeader => "Header",
        CoreOperation.WebTestProblem => "Problem",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "This operation does not read the answer of a web test."),
    };

    public static bool IsTestType(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return (type.Kind == CoreTypeKind.Record && IsTestType(type.Name)) || type.Arguments.Any(IsTestType);
    }

    public static bool IsTestType(string name) => name is not null && name.StartsWith(CoreBuiltInData.WebTestPrefix, StringComparison.Ordinal);
}
