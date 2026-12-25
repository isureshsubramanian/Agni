namespace Agni.Runtime;

internal static class WebAddressCheck
{
    private const int Longest = 2048;

    private const string Start = "https://";

    private const int LargestPort = 65535;

    private static readonly string[] InsideEndings = [".localhost", ".local", ".internal", ".home.arpa"];

    public static string? Problem(string text)
    {
        if (text.Length > Longest)
        {
            return "it is longer than 2048 characters";
        }

        if (!text.StartsWith(Start, StringComparison.Ordinal))
        {
            return "it does not start with https://";
        }

        string rest = text[Start.Length..];
        int end = rest.IndexOfAny(['/', '?', '#', '\\']);
        string authority = end < 0 ? rest : rest[..end];
        string after = end < 0 ? string.Empty : rest[end..];
        if (authority.Contains('@', StringComparison.Ordinal))
        {
            return "it holds a user name or password before the host";
        }

        string host = authority;
        int colon = authority.IndexOf(':', StringComparison.Ordinal);
        if (colon >= 0)
        {
            host = authority[..colon];
            string port = authority[(colon + 1)..];
            if (port.Length is 0 or > 5 || !port.All(char.IsAsciiDigit) || int.Parse(port, System.Globalization.CultureInfo.InvariantCulture) is 0 or > LargestPort)
            {
                return "the port after ':' is not a number from 1 to 65535";
            }
        }

        if (HostNameCheck.Problem(host) is { } problem)
        {
            return problem;
        }

        string lower = host.ToLowerInvariant();
        if (lower == "localhost" || InsideEndings.Any(ending => lower.EndsWith(ending, StringComparison.Ordinal)))
        {
            return "the host is inside this machine or network, not outside";
        }

        if (after.Length > 0 && after[0] != '/' && after[0] != '?' && after[0] != '#')
        {
            return "it holds '\\', which browsers read as '/'";
        }

        return AddressPartCheck.Problem(after);
    }
}
