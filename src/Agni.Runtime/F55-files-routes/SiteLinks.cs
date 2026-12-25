using System.Text;

namespace Agni.Runtime;

public static class SiteLinks
{
    public const char ValuePiece = 'v';

    public const char FixedPiece = 'f';

    public const string Present = "true";

    public static string? Problem(IReadOnlyList<string> pieces, string shape, IReadOnlyList<string> query)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(shape);
        ArgumentNullException.ThrowIfNull(query);
        if (shape.Length != pieces.Count || query.Count % 3 != 0)
        {
            throw new ArgumentException("The link shape does not match its pieces.", nameof(shape));
        }

        for (int i = 0; i < pieces.Count; i++)
        {
            if (shape[i] != ValuePiece)
            {
                continue;
            }

            if (pieces[i].Length == 0)
            {
                return "a value left a piece of the address empty";
            }

            if (pieces[i] is "." or "..")
            {
                return "a value made a piece of the address '.' or '..'";
            }
        }

        return Text(pieces, query).Length > WebAddressParts.Longest ? "the address with its values is longer than 2048 characters" : null;
    }

    public static string Text(IReadOnlyList<string> pieces, IReadOnlyList<string> query)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(query);
        var address = new StringBuilder("/");
        for (int i = 0; i < pieces.Count; i++)
        {
            if (i > 0)
            {
                address.Append('/');
            }

            address.Append(Uri.EscapeDataString(pieces[i]));
        }

        bool first = true;
        for (int i = 0; i + 2 < query.Count; i += 3)
        {
            if (!string.Equals(query[i + 2], Present, StringComparison.Ordinal))
            {
                continue;
            }

            address.Append(first ? '?' : '&').Append(Uri.EscapeDataString(query[i])).Append('=').Append(Uri.EscapeDataString(query[i + 1]));
            first = false;
        }

        return address.ToString();
    }

    public static string Build(AgniList<string> pieces, string shape, AgniList<string> query, SourceLocation location)
    {
        string[] path = WebAddressParts.Items(pieces);
        string[] pairs = WebAddressParts.Items(query);
        if (Problem(path, shape, pairs) is { } problem)
        {
            ProgramStop.Stop(StopKind.WebCallRefused, location, Refused(problem));
        }

        return Text(path, pairs);
    }

    public static string Refused(string problem) =>
        "the link cannot be made: " + problem + "; check the value before it goes into the link";
}
