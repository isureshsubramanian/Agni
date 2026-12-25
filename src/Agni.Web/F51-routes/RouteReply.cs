using System.Text;
using Agni.Runtime;

namespace Agni.Web;

internal sealed partial class RouteReply : WebCall
{
    public WebAnswer? Answer { get; private set; }

    public override object? Input(int parameter) => throw new InvalidOperationException("A reply has no inputs.");

    public override void Give(object? answer) => throw new InvalidOperationException("A reply is written with the reply parts.");

    public override void ReplyNothing() => Set(new WebAnswer(204));

    public override void ReplyJson(object? written) => Set(new WebAnswer(200, JsonText: Written(written)));

    public override void ReplyText(string text) => Set(new WebAnswer(200, Text: text));

    public override void ReplyCreated(object? written, string at)
    {
        if (!IsInside(at))
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("A created address must stay inside the site."));
        }

        Set(new WebAnswer(201, JsonText: Written(written), At: at));
    }

    public override void ReplyFailure(long status, string title, string kind, string detail)
    {
        if (status is < 400 or > 599)
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("A failure case has the status " + status + "."));
        }

        throw new WebFailureException((int)status, KindOf(kind), title, new InvalidOperationException(detail.Length == 0 ? kind : detail));
    }

    private void Set(WebAnswer answer)
    {
        if (Answer is not null)
        {
            throw new InvalidOperationException("A request is answered only once.");
        }

        Answer = answer;
    }

    private static string Written(object? written)
    {
        if (written is string text)
        {
            return text;
        }

        if (written is ISharedParts parts && written.GetType() is { IsGenericType: true } type)
        {
            object? part = parts.SharedParts()[0];
            if (type.GetGenericTypeDefinition() == typeof(AgniOk<,>) && part is string json)
            {
                return json;
            }

            if (part is JsonError error && error.Problems.Length > 0)
            {
                JsonProblem problem = error.Problems.ItemAt(0);
                throw new InvalidOperationException("The answer could not be written as JSON: " + problem.Place + " " + problem.Message);
            }
        }

        throw new InvalidOperationException("The answer was not written as JSON.");
    }

    private static bool IsInside(string at) =>
        at.StartsWith('/') && !(at.Length > 1 && at[1] == '/') && !at.Contains('\\', StringComparison.Ordinal) && !at.Any(char.IsControl);

    private static string KindOf(string name)
    {
        var kind = new StringBuilder();
        foreach (char letter in name)
        {
            if (char.IsAsciiLetterUpper(letter) && kind.Length > 0)
            {
                kind.Append('-');
            }

            kind.Append(char.IsAsciiLetterOrDigit(letter) ? char.ToLowerInvariant(letter) : '-');
        }

        return kind.Length == 0 ? "failure" : kind.ToString();
    }
}
