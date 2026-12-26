using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class AskerReader
{
    private const string Bearer = "Bearer ";

    public static async Task<Asker> FindAsync(HttpRequest request, IWhoIsAsking whoIsAsking, CancellationToken cancellationToken)
    {
        var authorization = request.Headers.Authorization;
        if (authorization.Count > 0)
        {
            string text = authorization.ToString();
            bool clear = authorization.Count == 1 && text.StartsWith(Bearer, StringComparison.OrdinalIgnoreCase) && text.Length > Bearer.Length;
            ProgramKey? key = clear ? await whoIsAsking.FindKeyAsync(text[Bearer.Length..], cancellationToken).ConfigureAwait(false) : null;
            return new Asker(null, key, KeyGiven: true);
        }

        string? number = CookieReader.One(request, CookieReader.SessionCookie);
        if (number is not { Length: 64 or 160 } || !number.All(char.IsAsciiHexDigit))
        {
            return new Asker(null, null, KeyGiven: false);
        }

        PersonSession? person = await whoIsAsking.FindSessionAsync(number, cancellationToken).ConfigureAwait(false);
        return new Asker(person, null, KeyGiven: false);
    }
}
