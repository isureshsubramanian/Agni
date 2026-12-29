using System.Buffers;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace AgniWeb.Front;

internal static class AccountErrors
{
    internal const string RequestLetters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";
    private static readonly SearchValues<char> Alphabet = SearchValues.Create(RequestLetters);

    internal static string? Page(HttpContext context, bool accountsEnabled, int port, int status, string number)
    {
        HttpRequest request = context.Request;
        if (!accountsEnabled || status is < 400 or > 599 || !request.IsHttps || request.Method != "GET"
            || RequestCheck.CanonicalHost(request.Headers.Host, port, https: true) is null
            || AccountRoutes.Find(context)?.Path != AccountRoutes.Root || !Navigation(request.Headers))
        {
            return null;
        }

        string advice = status switch
        {
            401 or 403 => "You cannot open this page right now. Contact the site operator if you need access.",
            404 => "This page could not be found. Check the address and try again.",
            429 => "There have been too many requests. Wait a little before trying again.",
            >= 500 => "The site cannot open this page right now. Please try again later.",
            _ => "The site could not process this request. Check the address and try again.",
        };
        PageText text = new();
        text.Append(PageTextElement.Heading1, "Account page unavailable")
            .Append(PageTextElement.Paragraph, advice);
        if (number is { Length: 9 } && number[4] == '-'
            && !number.AsSpan(0, 4).ContainsAnyExcept(Alphabet) && !number.AsSpan(5).ContainsAnyExcept(Alphabet))
        {
            text.Append(PageTextElement.Paragraph, "Reference number " + number);
        }

        return $"""
            <!doctype html>
            <html lang="en">
            <head>
              <meta charset="utf-8">
              <meta name="viewport" content="width=device-width, initial-scale=1">
              <meta name="color-scheme" content="light dark">
              <title>Account page unavailable</title>
            </head>
            <body>
              <main>
                {text}
                <p><a href="/agni-account">Return to the account page</a></p>
              </main>
            </body>
            </html>
            """;
    }

    private static bool Navigation(IHeaderDictionary headers) =>
        headers["Sec-Fetch-Mode"] is ["navigate"] && headers["Sec-Fetch-Dest"] is ["document"]
        && headers.Accept is [string accept] && MediaTypeHeaderValue.TryParseStrictList([accept], out var types)
        && types.Any(static type => type.MediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase)
            && type.Quality is null or > 0);
}
