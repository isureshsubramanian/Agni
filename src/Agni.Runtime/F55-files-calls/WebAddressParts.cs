using System.Text;

namespace Agni.Runtime;

public static class WebAddressParts
{
    public const int Longest = 2048;

    public static string? Problem(IReadOnlyList<string> pieces, IReadOnlyList<string> query)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(query);
        foreach (string piece in pieces)
        {
            if (piece.Length == 0)
            {
                return "an inserted value left a piece of the path empty";
            }

            if (piece is "." or "..")
            {
                return "an inserted value made a piece of the path '.' or '..'";
            }
        }

        if (query.Count % 2 != 0)
        {
            throw new ArgumentException("The query holds a name without a value.", nameof(query));
        }

        return null;
    }

    public static string Text(string site, IReadOnlyList<string> pieces, IReadOnlyList<string> query)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(query);
        var address = new StringBuilder(site);
        address.Append('/');
        for (int i = 0; i < pieces.Count; i++)
        {
            if (i > 0)
            {
                address.Append('/');
            }

            address.Append(Uri.EscapeDataString(pieces[i]));
        }

        for (int i = 0; i + 1 < query.Count; i += 2)
        {
            address.Append(i == 0 ? '?' : '&').Append(Uri.EscapeDataString(query[i])).Append('=').Append(Uri.EscapeDataString(query[i + 1]));
        }

        return address.ToString();
    }

    public static string? WholeProblem(string site, IReadOnlyList<string> pieces, IReadOnlyList<string> query)
    {
        if (Problem(pieces, query) is { } problem)
        {
            return problem;
        }

        return Text(site, pieces, query).Length > Longest ? "the address with its inserted values is longer than 2048 characters" : null;
    }

    public static string Build(string site, AgniList<string> pieces, AgniList<string> query, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(query);
        string[] path = Items(pieces);
        string[] pairs = Items(query);
        if (WholeProblem(site, path, pairs) is { } problem)
        {
            ProgramStop.Stop(StopKind.WebCallRefused, location, Refused(problem));
        }

        return Text(site, path, pairs);
    }

    public static string Refused(string problem) =>
        "the web address cannot be made: " + problem + "; check the value before it is inserted, or give the address to web_get, which answers Err(NotSent) instead";

    public static string[] Items(AgniList<string> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var items = new string[list.Length];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = list.ItemAt(i);
        }

        return items;
    }
}
