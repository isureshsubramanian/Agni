namespace Agni.Core;

public static class CoreWebCalls
{
    public const string NotInterpreted = "The reference interpreter does not call other sites; it builds the address and checks it, and the compiled program makes the call.";

    public static CoreType PartsType { get; } = CoreType.ListOf(CoreType.Text);

    public static bool Has(CoreOperation operation) => operation is >= CoreOperation.WebAddressText and <= CoreOperation.WebAnswerBody;

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        CoreOperation.WebAddressText => 3,
        CoreOperation.WebCall => 8,
        _ => 1,
    };

    public static string Method(CoreOperation operation) => operation switch
    {
        CoreOperation.WebAnswerKind => "KindOf",
        CoreOperation.WebAnswerStatus => "StatusOf",
        CoreOperation.WebAnswerBody => "BodyOf",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "This is not a step that reads an answer."),
    };
}
