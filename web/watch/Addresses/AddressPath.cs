namespace AgniWatch.Addresses;

internal static class AddressPath
{
    internal static bool IsLiteral(string path) =>
        path == "/" || (path is ['/', ..] && !path.EndsWith('/') && !path.Contains("//", StringComparison.Ordinal)
            && path.All(static letter => char.IsAsciiLetterLower(letter) || char.IsAsciiDigit(letter) || letter is '/' or '-' or '_'));

    internal static bool IsNumber(string method, string path, int mostBytes, string field)
    {
        if (method != "GET" || mostBytes != 0 || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(field))
        {
            return false;
        }

        int slash = path.LastIndexOf('/');
        return slash >= 0 && (slash == 0 || slash > 1 && IsLiteral(path[..slash]))
            && path.AsSpan(slash + 1).SequenceEqual("{" + field + "}");
    }
}
