using System.Net.Http.Headers;

namespace Agni.Web;

public sealed class OutgoingSecret
{
    private readonly string token;

    public OutgoingSecret(string token)
    {
        if (string.IsNullOrEmpty(token) || token.Any(static character =>
            !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '.' or '_' or '~' or '+' or '/' or '=')))
        {
            throw new ArgumentException("The bearer token has invalid characters.");
        }

        this.token = token;
    }

    internal AuthenticationHeaderValue Authorization() => new("Bearer", token);

    public override string ToString() => "(secret)";
}
