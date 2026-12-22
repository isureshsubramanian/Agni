using Microsoft.Extensions.AI;

namespace Agni.AssistAdapter;

internal static class Prompts
{
    public const string ItemsShape = "agni-items";

    public const string SentenceShape = "sentence";

    public const string YesNoWhyShape = "yes-no-why";

    public const string PromiseLinesShape = "promise-lines";

    private const string NoFences = "Never use Markdown or code fences, and add no greeting, heading or explanation.";

    public static string Instructions(AdapterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string body = request.ReplyShape switch
        {
            ItemsShape =>
                "You write code in Agni, a small programming language for .NET. The user message holds the task, the reply rules, "
                + "the file to change, the files it uses, the Agni kit and, in later rounds, feedback from agni check and agni verify on your last reply. "
                + "Follow the reply rules exactly. Reply with Agni declarations only, each one complete.",
            SentenceShape =>
                "You read an Agni function header followed by its promise lines (requires and ensures). "
                + "Say what the promises mean in one plain English sentence on one line. "
                + "Do not write code and do not start with a keyword such as requires, ensures or fn.",
            YesNoWhyShape =>
                "You get two texts: first a sentence that describes a function's promise, then the function's intent line. "
                + "Decide whether both say the same thing. Reply on one line: the word yes or no, then a colon and a short reason.",
            PromiseLinesShape =>
                "You get an Agni function header (lines starting 'header: '), its intent line ('intent: ') and any type rules ('type rule: '). "
                + "Write the promise the function should have as Agni requires and ensures lines only, one clause per line, each line starting with requires or ensures. "
                + "Do not repeat the header and do not write a body. If the request holds 'your previous answer: ' and 'error: ', correct that answer.",
            _ =>
                $"Answer the request below. The reply must have the shape called '{request.ReplyShape}'.",
        };
        return $"You answer requests from the Agni compiler (purpose: {request.Purpose}). {body} {NoFences}";
    }

    public static IReadOnlyList<ChatMessage> Messages(AdapterRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string user = string.Join("\n\n", request.Texts);
        if (user.Trim().Length == 0)
        {
            throw new AdapterException("the request's 'texts' are empty", AdapterException.BadRequest);
        }

        return
        [
            new ChatMessage(ChatRole.System, Instructions(request)),
            new ChatMessage(ChatRole.User, user),
        ];
    }

    public static string CleanReply(string reply, string replyShape)
    {
        string text = CleanFence(reply);
        return string.Equals(replyShape, "sentence", StringComparison.Ordinal)
            ? string.Join(' ', text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            : text;
    }

    private static string CleanFence(string reply)
    {
        ArgumentNullException.ThrowIfNull(reply);
        string text = reply.ReplaceLineEndings("\n").Trim();
        if (text.StartsWith("```", StringComparison.Ordinal) && text.EndsWith("```", StringComparison.Ordinal) && text.Length >= 6)
        {
            int firstLineEnd = text.IndexOf('\n', StringComparison.Ordinal);
            int lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLineEnd > 0 && lastFence > firstLineEnd)
            {
                text = text[(firstLineEnd + 1)..lastFence].Trim();
            }
        }

        return text;
    }
}
