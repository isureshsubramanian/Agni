namespace Agni.Web;

internal static class AddressReader
{
    public const int MostQueryValues = 100;

    public static RequestAddress Read(string raw)
    {
        if (raw.Length == 0 || raw[0] != '/')
        {
            throw Unclear();
        }

        int question = raw.IndexOf('?', StringComparison.Ordinal);
        string path = question < 0 ? raw : raw[..question];
        string query = question < 0 ? string.Empty : raw[(question + 1)..];
        string[] pieces = path == "/" ? [] : [.. path[1..].Split('/').Select(static piece => Decode(piece, inQuery: false))];
        var pairs = new List<KeyValuePair<string, string>>();
        if (query.Length > 0)
        {
            foreach (string pair in query.Split('&'))
            {
                if (pairs.Count >= MostQueryValues)
                {
                    throw Unclear();
                }

                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                string name = Decode(equals < 0 ? pair : pair[..equals], inQuery: true);
                string value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..], inQuery: true);
                pairs.Add(new KeyValuePair<string, string>(name, value));
            }
        }

        return new RequestAddress(pieces, pairs) { RawPath = path };
    }

    private static string Decode(string text, bool inQuery)
    {
        bool plain = text.All(static letter => letter is >= '!' and <= '~' and not ('\\' or '#' or '"' or '<' or '>'));
        if (!plain || !PercentText.TryDecode(text, plusIsSpace: inQuery, out string? decoded))
        {
            throw Unclear();
        }

        bool badPiece = !inQuery && (decoded.Any(static letter => letter is '/' or '\\' or '%' || char.IsControl(letter)) || decoded is "." or "..");
        if (badPiece)
        {
            throw Unclear();
        }

        return decoded;
    }

    internal static WebFailureException Unclear() => new(400, "bad-address", "The address is not clear");
}
