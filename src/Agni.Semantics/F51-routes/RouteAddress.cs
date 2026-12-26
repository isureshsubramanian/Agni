using Agni.Runtime;

namespace Agni.Semantics;

internal sealed record RouteAddress(IReadOnlyList<WebPiece> Pieces, IReadOnlyList<RouteQuery> Query, string? Problem)
{
    private static readonly string[] FrameworkWords = ["account", "health"];

    public bool IsReserved => Pieces.Count > 0 && !Pieces[0].IsValue && FrameworkWords.Contains(Pieces[0].Text, StringComparer.Ordinal);

    public static bool IsFrameworkAddress(string address) => FrameworkWords.Contains(address.Split('/')[1], StringComparer.Ordinal);

    public IEnumerable<string> Names => Pieces.Where(static piece => piece.IsValue).Select(static piece => piece.Text).Concat(Query.Select(static query => query.Parameter));

    public static RouteAddress Read(string text)
    {
        if (text.Length == 0 || text[0] != '/')
        {
            return Refused("An address starts with '/'.");
        }

        int mark = text.IndexOf('?', StringComparison.Ordinal);
        string path = mark < 0 ? text : text[..mark];
        var pieces = new List<WebPiece>();
        if (path != "/")
        {
            foreach (string piece in path[1..].Split('/'))
            {
                if (ReadPiece(piece) is not { } read)
                {
                    return Refused(PieceProblem(piece));
                }

                pieces.Add(read);
            }
        }

        var query = new List<RouteQuery>();
        if (mark >= 0)
        {
            foreach (string pair in text[(mark + 1)..].Split('&'))
            {
                int equal = pair.IndexOf('=', StringComparison.Ordinal);
                if (equal <= 0 || !IsFixedWord(pair[..equal]) || ReadPiece(pair[(equal + 1)..]) is not { IsValue: true } value)
                {
                    return Refused($"After '?' stand pairs such as word={{word}}, split by '&'; '{pair}' is not one.");
                }

                if (query.Any(q => string.Equals(q.Key, pair[..equal], StringComparison.Ordinal)))
                {
                    return Refused($"The query name '{pair[..equal]}' stands twice.");
                }

                query.Add(new RouteQuery(pair[..equal], value.Text));
            }
        }

        return new RouteAddress(pieces, query, null);
    }

    private static RouteAddress Refused(string problem) => new([], [], problem);

    private static WebPiece? ReadPiece(string piece)
    {
        if (piece.Length >= 3 && piece[0] == '{' && piece[^1] == '}' && IsName(piece[1..^1]))
        {
            return new WebPiece(piece[1..^1], IsValue: true);
        }

        return IsFixedWord(piece) && piece is not ("." or "..") ? new WebPiece(piece, IsValue: false) : null;
    }

    private static string PieceProblem(string piece) =>
        piece.Length == 0 ? "An address has no empty piece: no two '/' in a row and no '/' at the end."
        : piece is "." or ".." ? "An address has no '.' or '..' piece."
        : piece.Contains('{', StringComparison.Ordinal) || piece.Contains('}', StringComparison.Ordinal)
            ? $"A piece is a fixed word or exactly one {{name}}, where the name is written like a parameter; '{piece}' is neither."
            : $"A fixed word holds only lower-case letters, digits and -_.~, which need no encoding; '{piece}' has others.";

    private static bool IsFixedWord(string word) =>
        word.Length > 0 && word.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-' or '_' or '.' or '~');

    private static bool IsName(string name) =>
        name.Length > 0 && name[0] is >= 'a' and <= 'z' or '_' && name.All(static c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_');
}
