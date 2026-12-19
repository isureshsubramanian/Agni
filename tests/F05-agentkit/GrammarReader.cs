namespace Agni.Tests.AgentKit;

internal sealed record GrammarToken(string Kind, string Text, int Line, bool BreakAfter);

internal sealed record GrammarVerdict(bool Accepted, string Reason);

internal sealed class GrammarReader
{
    private const string TokenRule = "TOKEN";
    private const string TextRule = "TEXT";
    private const string FileRule = "file";
    private static readonly string[] Trivia = ["SPACE", "LINE_BREAK", "COMMENT"];
    private static readonly string[] Needed = [TokenRule, TextRule, FileRule, "GOES_ON_AFTER", "GOES_ON_BEFORE", .. Trivia];

    private readonly EbnfGrammar _grammar;

    public GrammarReader(EbnfGrammar grammar)
    {
        _grammar = grammar;
        foreach (string needed in Needed)
        {
            if (!grammar.Rules.ContainsKey(needed))
            {
                throw new FormatException($"The grammar has no rule '{needed}'.");
            }
        }
    }

    public GrammarVerdict Read(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string text = source.StartsWith('\uFEFF') ? source[1..] : source;
        var characters = new CharacterMatcher(this, text);
        List<GrammarToken>? tokens = characters.CutFile(out string problem);
        if (tokens is null)
        {
            return new GrammarVerdict(false, problem);
        }

        List<GrammarToken> withEnds = AddLineEnds(tokens);
        var matcher = new TokenMatcher(this, withEnds);
        if (matcher.Ends(new EbnfReference(FileRule), 0).Contains(withEnds.Count))
        {
            return new GrammarVerdict(true, "accepted");
        }

        GrammarToken stuck = withEnds[Math.Min(matcher.Farthest, withEnds.Count - 1)];
        return new GrammarVerdict(false, $"no rule fits at line {stuck.Line}, near '{stuck.Text}'");
    }

    private bool FullyMatches(string rule, GrammarToken token) =>
        token.Kind != TextRule && new CharacterMatcher(this, token.Text).Ends(new EbnfReference(rule), 0).Contains(token.Text.Length);

    private List<GrammarToken> AddLineEnds(List<GrammarToken> tokens)
    {
        var result = new List<GrammarToken>();
        var open = new List<string>();
        for (int i = 0; i < tokens.Count; i++)
        {
            GrammarToken token = tokens[i];
            result.Add(token);
            if (token.Kind == "SYMBOL")
            {
                Track(token.Text, open);
            }

            bool last = i == tokens.Count - 1;
            if (last)
            {
                result.Add(new GrammarToken(EbnfGrammar.LineEnd, "end of file", token.Line, false));
                continue;
            }

            if (!token.BreakAfter)
            {
                continue;
            }

            bool insideParens = open.Count > 0 && open[^1] is "(" or "[";
            bool startsElseArm = tokens[i + 1].Text == "else" && i + 2 < tokens.Count && tokens[i + 2].Text == "=>";
            if (insideParens || FullyMatches("GOES_ON_AFTER", token) || (FullyMatches("GOES_ON_BEFORE", tokens[i + 1]) && !startsElseArm))
            {
                continue;
            }

            result.Add(new GrammarToken(EbnfGrammar.LineEnd, "end of line", token.Line, false));
        }

        return result;
    }

    private static void Track(string symbol, List<string> open)
    {
        string? opener = symbol switch
        {
            ")" => "(",
            "]" => "[",
            "}" => "{",
            _ => null,
        };
        if (symbol is "(" or "[" or "{")
        {
            open.Add(symbol);
        }
        else if (opener is not null && open.Contains(opener))
        {
            while (open[^1] != opener)
            {
                open.RemoveAt(open.Count - 1);
            }

            open.RemoveAt(open.Count - 1);
        }
    }

    private abstract class Matcher
    {
        private readonly Dictionary<(string Rule, int Position), HashSet<int>> _memo = [];

        protected Matcher(GrammarReader reader)
        {
            Reader = reader;
        }

        protected GrammarReader Reader { get; }

        protected EbnfGrammar Grammar => Reader._grammar;

        public HashSet<int> Ends(Ebnf node, int position)
        {
            switch (node)
            {
                case EbnfSequence sequence:
                    var current = new HashSet<int> { position };
                    foreach (Ebnf item in sequence.Items)
                    {
                        var next = new HashSet<int>();
                        foreach (int at in current)
                        {
                            next.UnionWith(Ends(item, at));
                        }

                        if (next.Count == 0)
                        {
                            return next;
                        }

                        current = next;
                    }

                    return current;
                case EbnfChoice choice:
                    var any = new HashSet<int>();
                    foreach (Ebnf option in choice.Options)
                    {
                        any.UnionWith(Ends(option, position));
                    }

                    return any;
                case EbnfOptional optional:
                    HashSet<int> maybe = Ends(optional.Inner, position);
                    maybe.Add(position);
                    return maybe;
                case EbnfRepeat repeat:
                    var reached = new HashSet<int> { position };
                    var waiting = new Queue<int>();
                    waiting.Enqueue(position);
                    while (waiting.TryDequeue(out int at))
                    {
                        foreach (int end in Ends(repeat.Inner, at))
                        {
                            if (reached.Add(end))
                            {
                                waiting.Enqueue(end);
                            }
                        }
                    }

                    return reached;
                case EbnfExcept except:
                    HashSet<int> kept = Ends(except.Main, position);
                    if (kept.Count > 0)
                    {
                        kept.ExceptWith(Ends(except.Excluded, position));
                    }

                    return kept;
                case EbnfReference reference when OwnsRule(reference.Name):
                    return [.. Rule(reference.Name, position)];
                default:
                    return Primitive(node, position);
            }
        }

        protected abstract bool OwnsRule(string name);

        protected abstract HashSet<int> Primitive(Ebnf node, int position);

        private HashSet<int> Rule(string name, int position)
        {
            if (_memo.TryGetValue((name, position), out HashSet<int>? known))
            {
                return known;
            }

            _memo[(name, position)] = [];
            HashSet<int> ends = Ends(Grammar.Rules[name], position);
            _memo[(name, position)] = ends;
            return ends;
        }
    }

    private sealed class CharacterMatcher : Matcher
    {
        private readonly string _text;
        private readonly Dictionary<int, int> _holeEnds = [];

        public CharacterMatcher(GrammarReader reader, string text)
            : base(reader)
        {
            _text = text;
        }

        public List<GrammarToken>? CutFile(out string problem)
        {
            var tokens = new List<GrammarToken>();
            int position = SkipTrivia(0, allowLineBreaks: true, out _);
            while (position < _text.Length)
            {
                GrammarToken? token = NextToken(position, out int end);
                if (token is null)
                {
                    problem = $"no token can start at line {LineAt(position)}: '{_text[position]}'";
                    return null;
                }

                position = SkipTrivia(end, allowLineBreaks: true, out bool sawBreak);
                tokens.Add(token with { BreakAfter = sawBreak });
            }

            problem = string.Empty;
            return tokens;
        }

        protected override bool OwnsRule(string name) => EbnfGrammar.IsCharacterRule(name);

        protected override HashSet<int> Primitive(Ebnf node, int position)
        {
            bool more = position < _text.Length;
            switch (node)
            {
                case EbnfLiteral literal:
                    return position + literal.Text.Length <= _text.Length
                        && string.CompareOrdinal(_text, position, literal.Text, 0, literal.Text.Length) == 0
                        ? [position + literal.Text.Length]
                        : [];
                case EbnfRange range:
                    return more && _text[position] >= range.From && _text[position] <= range.To ? [position + 1] : [];
                case EbnfSpecial special:
                    char? wanted = special.Text switch
                    {
                        "tab" => '\t',
                        "line feed" => '\n',
                        "carriage return" => '\r',
                        _ => null,
                    };
                    if (special.Text == "any character")
                    {
                        return more ? [position + 1] : [];
                    }

                    if (wanted is not null)
                    {
                        return more && _text[position] == wanted ? [position + 1] : [];
                    }

                    int holeEnd = Hole(special.Text, position);
                    return holeEnd < 0 ? [] : [holeEnd];
                default:
                    throw new InvalidOperationException($"A rule on characters cannot use {node}.");
            }
        }

        private int Hole(string rule, int start)
        {
            if (_holeEnds.TryGetValue(start, out int known))
            {
                return known;
            }

            _holeEnds[start] = -1;
            var tokens = new List<GrammarToken>();
            int depth = 0;
            int position = SkipTrivia(start, allowLineBreaks: false, out _);
            while (position < _text.Length)
            {
                if (_text[position] == '}' && depth == 0)
                {
                    break;
                }

                GrammarToken? token = NextToken(position, out int end);
                if (token is null)
                {
                    return -1;
                }

                depth += token is { Kind: "SYMBOL", Text: "{" } ? 1 : token is { Kind: "SYMBOL", Text: "}" } ? -1 : 0;
                tokens.Add(token);
                position = SkipTrivia(end, allowLineBreaks: false, out _);
            }

            if (position >= _text.Length || tokens.Count == 0
                || !new TokenMatcher(Reader, tokens).Ends(new EbnfReference(rule), 0).Contains(tokens.Count))
            {
                return -1;
            }

            _holeEnds[start] = position;
            return position;
        }

        private GrammarToken? NextToken(int position, out int end)
        {
            end = position;
            string? kind = null;
            Ebnf token = Grammar.Rules[TokenRule];
            IReadOnlyList<Ebnf> options = token is EbnfChoice choice ? choice.Options : [token];
            foreach (Ebnf option in options)
            {
                HashSet<int> ends = Ends(option, position);
                int longest = ends.Count == 0 ? position : ends.Max();
                if (longest > end)
                {
                    end = longest;
                    kind = option is EbnfReference reference ? reference.Name : "LITERAL";
                }
            }

            return kind is null ? null : new GrammarToken(kind, _text[position..end], LineAt(position), false);
        }

        private int SkipTrivia(int position, bool allowLineBreaks, out bool sawBreak)
        {
            sawBreak = false;
            while (position < _text.Length)
            {
                int best = position;
                foreach (string rule in Trivia)
                {
                    HashSet<int> ends = Ends(new EbnfReference(rule), position);
                    if (ends.Count > 0 && ends.Max() > best)
                    {
                        best = ends.Max();
                    }
                }

                if (best == position)
                {
                    break;
                }

                bool isBreak = Ends(new EbnfReference("LINE_BREAK"), position).Contains(best);
                if (isBreak && !allowLineBreaks)
                {
                    break;
                }

                sawBreak |= isBreak;
                position = best;
            }

            return position;
        }

        private int LineAt(int position) => 1 + _text.AsSpan(0, Math.Min(position, _text.Length)).Count('\n');
    }

    private sealed class TokenMatcher : Matcher
    {
        private readonly List<GrammarToken> _tokens;

        public TokenMatcher(GrammarReader reader, List<GrammarToken> tokens)
            : base(reader)
        {
            _tokens = tokens;
        }

        public int Farthest { get; private set; }

        protected override bool OwnsRule(string name) => !EbnfGrammar.IsCharacterRule(name);

        protected override HashSet<int> Primitive(Ebnf node, int position)
        {
            if (position >= _tokens.Count)
            {
                return [];
            }

            GrammarToken token = _tokens[position];
            bool fits = node switch
            {
                EbnfLiteral literal => token.Kind is not (TextRule or EbnfGrammar.LineEnd) && token.Text == literal.Text,
                EbnfReference reference => token.Kind == reference.Name,
                _ => throw new InvalidOperationException($"A rule on tokens cannot use {node}."),
            };
            if (!fits)
            {
                return [];
            }

            Farthest = Math.Max(Farthest, position + 1);
            return [position + 1];
        }
    }
}
