namespace Agni.AssistAdapter;

internal static class EchoReplies
{
    public static string For(AdapterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.ReplyShape switch
        {
            Prompts.ItemsShape => "fn adapter_echo() -> Int {\n    return 1\n}",
            Prompts.SentenceShape => "The function keeps the promises written on it.",
            Prompts.YesNoWhyShape => "yes: the echo adapter always agrees.",
            Prompts.PromiseLinesShape => "ensures true",
            _ => "echo",
        };
    }
}
