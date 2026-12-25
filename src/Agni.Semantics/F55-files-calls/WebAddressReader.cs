using System.Globalization;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

public static class WebAddressReader
{
    private const int LargestPort = 65535;

    private const string Unreserved = "-._~";

    private const string Allowed = "letters, digits and - . _ ~";

    public static bool IsWebAddress(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.Kind is SyntaxKind.LiteralExpression or SyntaxKind.TextExpression
            && node.ChildTokens().FirstOrDefault() is { Token.IsWebAddress: true };
    }

    public static IEnumerable<SyntaxNode> Values(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return node.ChildNodes().Where(static n => n.Kind == SyntaxKind.TextHole)
            .Select(TreeReader.FirstExpression)
            .OfType<SyntaxNode>();
    }

    public static (WebAddressShape? Shape, WebAddressProblem? Problem) Read(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var parts = new List<WebAddressPart>();
        foreach (SyntaxElement child in node.Children)
        {
            if (child is SyntaxToken { Kind: TokenKind.TextLiteral or TokenKind.TextStart or TokenKind.TextMiddle or TokenKind.TextEnd } token)
            {
                if (token.IsMissing || token.Token.IsMalformed)
                {
                    return (null, new("the address is not closed with a double quote", null));
                }

                parts.Add(new WebAddressPart(token.Token.TextValue ?? string.Empty, null));
            }
            else if (child is SyntaxNode { Kind: SyntaxKind.TextHole } hole)
            {
                if (TreeReader.FirstExpression(hole) is not { } value)
                {
                    return (null, new("an inserted value is empty", null));
                }

                parts.Add(new WebAddressPart(null, value));
            }
        }

        return new Reading(parts).Read();
    }

    private sealed class Reading(List<WebAddressPart> parts)
    {
        private readonly List<(char Letter, SyntaxNode? Value)> _items = Flatten(parts);
        private int _at;

        public (WebAddressShape?, WebAddressProblem?) Read()
        {
            if (_items.Sum(static item => item.Value is null ? 1 : 0) > WebAddressParts.Longest)
            {
                return Fail("it is longer than 2048 characters");
            }

            string written = WrittenStart();
            if (!written.StartsWith(WebSite.Start, StringComparison.Ordinal))
            {
                return Fail(written.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "it starts with http://; a call to another site always uses https://"
                    : written.StartsWith(WebSite.Start, StringComparison.OrdinalIgnoreCase)
                        ? "write https:// in small letters"
                        : "it does not start with https://");
            }

            _at = WebSite.Start.Length;
            int siteStart = _at;
            while (_at < _items.Count && _items[_at].Value is null && _items[_at].Letter is not ('/' or '?' or '#'))
            {
                _at++;
            }

            if (_at < _items.Count && _items[_at].Value is { } early)
            {
                return Fail("the site is written out in the program; a value cannot stand in it", early);
            }

            string authority = new([.. _items.Skip(siteStart).Take(_at - siteStart).Select(static item => item.Letter)]);
            if (SiteProblem(authority, out string host, out int port) is { } siteProblem)
            {
                return Fail(siteProblem);
            }

            var pieces = new List<IReadOnlyList<WebAddressPart>>();
            var query = new List<WebQueryPair>();
            if (At('/'))
            {
                _at++;
                if (!(AtEnd || At('?') || At('#')))
                {
                    if (ReadPieces(pieces) is { } pathProblem)
                    {
                        return Fail(pathProblem.Message, pathProblem.Value);
                    }
                }
            }

            if (At('#'))
            {
                return Fail("it holds '#'; a fragment is never sent to another site");
            }

            if (At('?'))
            {
                _at++;
                if (ReadQuery(query) is { } queryProblem)
                {
                    return Fail(queryProblem.Message, queryProblem.Value);
                }
            }

            string site = WebSite.Start + authority;
            return (new WebAddressShape(site, WebSite.Listed(host, port), pieces, query), null);
        }

        private bool AtEnd => _at >= _items.Count;

        private bool At(char letter) => !AtEnd && _items[_at].Value is null && _items[_at].Letter == letter;

        private string WrittenStart() =>
            new([.. _items.TakeWhile(static item => item.Value is null).Take(WebSite.Start.Length).Select(static item => item.Letter)]);

        private WebAddressProblem? ReadPieces(List<IReadOnlyList<WebAddressPart>> pieces)
        {
            while (true)
            {
                var piece = new List<WebAddressPart>();
                var text = new System.Text.StringBuilder();
                while (!AtEnd && !At('/') && !At('?') && !At('#'))
                {
                    (char letter, SyntaxNode? value) = _items[_at];
                    if (value is not null)
                    {
                        Flush(text, piece);
                        piece.Add(new WebAddressPart(null, value));
                    }
                    else if (LetterProblem(letter) is { } problem)
                    {
                        return new(problem, null);
                    }
                    else
                    {
                        text.Append(letter);
                    }

                    _at++;
                }

                Flush(text, piece);
                if (piece.Count == 0)
                {
                    return new("a piece of the path is empty: it has two '/' in a row or ends with '/'", null);
                }

                if (piece is [{ Written: "." or ".." }])
                {
                    return new("a piece of the path is '.' or '..', which would leave the path", null);
                }

                pieces.Add(piece);
                if (!At('/'))
                {
                    return null;
                }

                _at++;
            }
        }

        private WebAddressProblem? ReadQuery(List<WebQueryPair> query)
        {
            while (true)
            {
                var name = new System.Text.StringBuilder();
                while (!AtEnd && !At('=') && !At('&') && !At('#'))
                {
                    (char letter, SyntaxNode? held) = _items[_at];
                    if (held is not null)
                    {
                        return new("a query name is written out; a value stands only after '='", held);
                    }

                    if (letter == '?' || LetterProblem(letter) is not null)
                    {
                        return new(LetterProblem(letter) ?? "it holds a second '?'", null);
                    }

                    name.Append(letter);
                    _at++;
                }

                if (name.Length == 0 || !At('='))
                {
                    return new(name.Length == 0 ? "a query pair has no name" : "the query name '" + name + "' has no '=' and value", null);
                }

                _at++;
                var value = new List<WebAddressPart>();
                var text = new System.Text.StringBuilder();
                while (!AtEnd && !At('&') && !At('#'))
                {
                    (char letter, SyntaxNode? inserted) = _items[_at];
                    if (inserted is not null)
                    {
                        Flush(text, value);
                        value.Add(new WebAddressPart(null, inserted));
                    }
                    else if (letter == '?' || letter == '=' || LetterProblem(letter) is not null)
                    {
                        return new(LetterProblem(letter) ?? "a query value holds '" + letter + "'; insert it as a value", null);
                    }
                    else
                    {
                        text.Append(letter);
                    }

                    _at++;
                }

                Flush(text, value);
                query.Add(new WebQueryPair(name.ToString(), value));
                if (At('#'))
                {
                    return new("it holds '#'; a fragment is never sent to another site", null);
                }

                if (AtEnd)
                {
                    return null;
                }

                _at++;
                if (AtEnd)
                {
                    return new("the query ends with '&'", null);
                }
            }
        }

        private static void Flush(System.Text.StringBuilder text, List<WebAddressPart> into)
        {
            if (text.Length > 0)
            {
                into.Add(new WebAddressPart(text.ToString(), null));
                text.Clear();
            }
        }

        private static string? LetterProblem(char letter) =>
            char.IsAsciiLetterOrDigit(letter) || Unreserved.Contains(letter, StringComparison.Ordinal) ? null
            : letter == '%' ? "it holds '%'; write the character itself in an inserted value, which is encoded"
            : letter == '\\' ? "it holds '\\', which some programs read as '/'"
            : letter == '@' ? "it holds '@'; insert such a character as a value"
            : char.IsWhiteSpace(letter) || char.IsControl(letter) ? "it holds a space or control character; insert it as a value"
            : "it holds '" + letter + "'; only " + Allowed + " are written in a path or query, other characters are inserted as values";

        private static string? SiteProblem(string authority, out string host, out int port)
        {
            host = authority;
            port = WebSite.UsualPort;
            if (authority.Contains('@', StringComparison.Ordinal))
            {
                return "it holds a user name before the site; give a key with 'bearer:' instead";
            }

            if (authority.StartsWith('['))
            {
                return "the site is a number address; write the name of the site";
            }

            int colon = authority.LastIndexOf(':');
            if (colon >= 0)
            {
                host = authority[..colon];
                string written = authority[(colon + 1)..];
                if (written.Length is 0 or > 5 || !written.All(char.IsAsciiDigit) || written[0] == '0'
                    || int.Parse(written, CultureInfo.InvariantCulture) is var number && number > LargestPort)
                {
                    return "the port after ':' is not a number from 1 to 65535";
                }

                port = int.Parse(written, CultureInfo.InvariantCulture);
            }

            if (host.StartsWith('[') || (host.Length > 0 && host.All(static c => char.IsAsciiDigit(c) || c == '.')))
            {
                return "the site is a number address; write the name of the site";
            }

            if (host.EndsWith('.'))
            {
                return "the site name ends with a dot; write it without the dot";
            }

            if (host.Any(char.IsAsciiLetterUpper))
            {
                return "write the site name in small letters, as in " + host.ToLowerInvariant();
            }

            return WebValueChecks.Problem(WebValueChecks.WebAddress, WebSite.Start + host) is { } problem ? problem : null;
        }

        private static (WebAddressShape?, WebAddressProblem?) Fail(string message, SyntaxNode? value = null) => (null, new(message, value));

        private static List<(char, SyntaxNode?)> Flatten(List<WebAddressPart> parts)
        {
            var items = new List<(char, SyntaxNode?)>();
            foreach (WebAddressPart part in parts)
            {
                if (part.Value is { } value)
                {
                    items.Add(('\0', value));
                }
                else
                {
                    items.AddRange(part.Written!.Select(static letter => (letter, (SyntaxNode?)null)));
                }
            }

            return items;
        }
    }
}
