using System.Text;

namespace Agni.Tests.AgentKit;

internal abstract record Ebnf;

internal sealed record EbnfLiteral(string Text) : Ebnf;

internal sealed record EbnfRange(char From, char To) : Ebnf;

internal sealed record EbnfReference(string Name) : Ebnf;

internal sealed record EbnfSpecial(string Text) : Ebnf;

internal sealed record EbnfSequence(IReadOnlyList<Ebnf> Items) : Ebnf;

internal sealed record EbnfChoice(IReadOnlyList<Ebnf> Options) : Ebnf;

internal sealed record EbnfOptional(Ebnf Inner) : Ebnf;

internal sealed record EbnfRepeat(Ebnf Inner) : Ebnf;

internal sealed record EbnfExcept(Ebnf Main, Ebnf Excluded) : Ebnf;

internal sealed class EbnfGrammar
{
    public const string LineEnd = "NL";

    private static readonly string[] KnownSpecials = ["any character", "tab", "line feed", "carriage return"];

    private readonly List<(char Kind, string Text, int Line)> _tokens = [];
    private int _at;

    private EbnfGrammar()
    {
    }

    public Dictionary<string, Ebnf> Rules { get; } = new(StringComparer.Ordinal);

    public static bool IsCharacterRule(string name) => name.Length > 0 && char.IsAsciiLetterUpper(name[0]);

    public static EbnfGrammar Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var grammar = new EbnfGrammar();
        grammar.Cut(text);
        while (grammar._at < grammar._tokens.Count)
        {
            (char kind, string name, int line) = grammar.Next();
            if (kind != 'i')
            {
                throw new FormatException($"Line {line}: a rule name was expected, found '{name}'.");
            }

            grammar.Expect("=");
            Ebnf body = grammar.ParseChoice();
            grammar.Expect(";");
            if (!grammar.Rules.TryAdd(name, body))
            {
                throw new FormatException($"Line {line}: the rule '{name}' is defined twice.");
            }
        }

        grammar.Validate();
        return grammar;
    }

    private void Validate()
    {
        foreach ((string name, Ebnf body) in Rules)
        {
            foreach (Ebnf node in Walk(body))
            {
                if (node is EbnfReference reference && reference.Name != LineEnd && !Rules.ContainsKey(reference.Name))
                {
                    throw new FormatException($"The rule '{name}' uses '{reference.Name}', which is not defined.");
                }

                if (node is EbnfSpecial special && !KnownSpecials.Contains(special.Text)
                    && (!Rules.ContainsKey(special.Text) || IsCharacterRule(special.Text)))
                {
                    throw new FormatException($"The rule '{name}' uses the unknown special sequence '? {special.Text} ?'.");
                }
            }
        }
    }

    private static IEnumerable<Ebnf> Walk(Ebnf node)
    {
        yield return node;
        IEnumerable<Ebnf> children = node switch
        {
            EbnfSequence sequence => sequence.Items,
            EbnfChoice choice => choice.Options,
            EbnfOptional optional => [optional.Inner],
            EbnfRepeat repeat => [repeat.Inner],
            EbnfExcept except => [except.Main, except.Excluded],
            _ => [],
        };
        foreach (Ebnf child in children)
        {
            foreach (Ebnf inner in Walk(child))
            {
                yield return inner;
            }
        }
    }

    private Ebnf ParseChoice()
    {
        var options = new List<Ebnf> { ParseSequence() };
        while (Peek("|"))
        {
            _at++;
            options.Add(ParseSequence());
        }

        return options.Count == 1 ? options[0] : new EbnfChoice(options);
    }

    private Ebnf ParseSequence()
    {
        var items = new List<Ebnf>();
        while (_at < _tokens.Count && !Peek("|") && !Peek(";") && !Peek(")") && !Peek("]") && !Peek("}"))
        {
            items.Add(ParseExcept());
        }

        if (items.Count == 0)
        {
            throw new FormatException($"Line {CurrentLine()}: an empty alternative is not allowed.");
        }

        return items.Count == 1 ? items[0] : new EbnfSequence(items);
    }

    private Ebnf ParseExcept()
    {
        Ebnf main = ParseFactor();
        while (Peek("-"))
        {
            _at++;
            main = new EbnfExcept(main, ParseFactor());
        }

        return main;
    }

    private Ebnf ParseFactor()
    {
        (char kind, string text, int line) = Next();
        switch (kind)
        {
            case 'i':
                return new EbnfReference(text);
            case '?':
                return new EbnfSpecial(text);
            case 's' when Peek(".."):
                _at++;
                (char toKind, string to, int toLine) = Next();
                if (toKind != 's' || text.Length != 1 || to.Length != 1)
                {
                    throw new FormatException($"Line {toLine}: a range is written \"a\" .. \"z\" with one character on each side.");
                }

                return new EbnfRange(text[0], to[0]);
            case 's':
                return new EbnfLiteral(text);
            case 'p' when text == "(":
                Ebnf group = ParseChoice();
                Expect(")");
                return group;
            case 'p' when text == "[":
                Ebnf optional = ParseChoice();
                Expect("]");
                return new EbnfOptional(optional);
            case 'p' when text == "{":
                Ebnf repeat = ParseChoice();
                Expect("}");
                return new EbnfRepeat(repeat);
            default:
                throw new FormatException($"Line {line}: '{text}' cannot start a part of a rule.");
        }
    }

    private bool Peek(string punctuation) =>
        _at < _tokens.Count && _tokens[_at].Kind == 'p' && _tokens[_at].Text == punctuation;

    private (char Kind, string Text, int Line) Next() =>
        _at < _tokens.Count ? _tokens[_at++] : throw new FormatException("The grammar ends in the middle of a rule.");

    private int CurrentLine() => _at < _tokens.Count ? _tokens[_at].Line : -1;

    private void Expect(string punctuation)
    {
        if (!Peek(punctuation))
        {
            throw new FormatException($"Line {CurrentLine()}: '{punctuation}' was expected.");
        }

        _at++;
    }

    private void Cut(string text)
    {
        int line = 1;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '\n')
            {
                line++;
                i++;
            }
            else if (char.IsWhiteSpace(c))
            {
                i++;
            }
            else if (c == '(' && i + 1 < text.Length && text[i + 1] == '*')
            {
                int close = text.IndexOf("*)", i + 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    throw new FormatException($"Line {line}: a comment is never closed.");
                }

                line += text.AsSpan(i, close - i).Count('\n');
                i = close + 2;
            }
            else if (c is '"' or '\'' or '?')
            {
                int close = text.IndexOf(c, i + 1);
                if (close < 0 || text.AsSpan(i, close - i).Contains('\n'))
                {
                    throw new FormatException($"Line {line}: {c} is not closed on the same line.");
                }

                string inner = text[(i + 1)..close];
                _tokens.Add((c == '?' ? '?' : 's', c == '?' ? inner.Trim() : inner, line));
                i = close + 1;
            }
            else if (char.IsAsciiLetter(c) || c == '_')
            {
                var word = new StringBuilder();
                while (i < text.Length && (char.IsAsciiLetterOrDigit(text[i]) || text[i] == '_'))
                {
                    word.Append(text[i++]);
                }

                _tokens.Add(('i', word.ToString(), line));
            }
            else if (c == '.' && i + 1 < text.Length && text[i + 1] == '.')
            {
                _tokens.Add(('p', "..", line));
                i += 2;
            }
            else if ("=;|[]{}()-".Contains(c, StringComparison.Ordinal))
            {
                _tokens.Add(('p', c.ToString(), line));
                i++;
            }
            else
            {
                throw new FormatException($"Line {line}: '{c}' is not part of the grammar notation.");
            }
        }
    }
}
