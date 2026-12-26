namespace Agni.Runtime;

public static class WebCallChecks
{
    public const string InTest = "a test called another site; a test never uses the network. Put the work that follows the answer into a function that takes the answer as a parameter, and hand that function a made-up answer in the test";

    public const string InTransaction = "a call to another site was made while a database transaction is open; the transaction would wait for the other site. Call the site before or after the 'transaction' block";

    public static string? Refusal(string method, bool pretended = false)
    {
        ArgumentNullException.ThrowIfNull(method);
        if (AgniDatabase.ForTests && !pretended)
        {
            return InTest;
        }

        if (method != "get" && CurrentAsker.Now is { } asking && asking.Route.StartsWith("GET ", StringComparison.Ordinal))
        {
            return "the get route " + asking.Route + " called another site with web_" + method + ", which may change something there; a get route only reads. Answer with a post, put or delete route instead";
        }

        return OpenTransactions.Any() ? InTransaction : null;
    }

    public static bool BearerFits(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return token.Length > 0 && token.All(static letter =>
            char.IsAsciiLetterOrDigit(letter) || letter is '-' or '.' or '_' or '~' or '+' or '/' or '=');
    }

    public static string? NotSent(string site, IReadOnlyList<string> pieces, IReadOnlyList<string> query, string bearer, bool hasBearer) =>
        WebAddressParts.WholeProblem(site, pieces, query) ?? (hasBearer && !BearerFits(bearer) ? "the bearer Secret holds characters a bearer token cannot have" : null);
}
