namespace Agni.Web;

internal static class AnswerShape
{
    public static WebAnswer From(WebRequestCall call)
    {
        if (!call.Given)
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("The handler gave no answer."));
        }

        return call.Answer switch
        {
            WebAnswer answer => answer,
            null => new WebAnswer(200),
            string text => new WebAnswer(200, Text: text),
            long or double or bool or IReadOnlyDictionary<string, object?> or IReadOnlyList<object?> => new WebAnswer(200, Json: call.Answer),
            _ => throw new WebFailureException(500, "unexpected", "Something went wrong",
                new InvalidOperationException("An answer of type " + call.Answer.GetType().Name + " cannot be written yet.")),
        };
    }
}
