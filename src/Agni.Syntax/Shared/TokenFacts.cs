namespace Agni.Syntax;

public static class TokenFacts
{
    public static IReadOnlyList<string> ReservedWords { get; } =
    [
        "fn", "let", "var", "record", "choice", "interface", "type", "use", "pub", "test", "foreign", "keeper", "lemma",
        "if", "else", "match", "for", "in", "while", "return", "break", "continue", "yield",
        "and", "or", "not",
        "requires", "ensures", "invariant", "decreases", "forall", "exists", "assert", "where", "calc", "refines",
        "mut", "owned", "frozen", "with", "parallel",
        "async", "await",
    ];

    public static IReadOnlyList<string> BuiltInNames { get; } = ["true", "false", "result", "old", "value"];

    public static TokenKind WordKind(ReadOnlySpan<char> word) => word switch
    {
        "fn" => TokenKind.FnKeyword,
        "let" => TokenKind.LetKeyword,
        "var" => TokenKind.VarKeyword,
        "record" => TokenKind.RecordKeyword,
        "choice" => TokenKind.ChoiceKeyword,
        "interface" => TokenKind.InterfaceKeyword,
        "type" => TokenKind.TypeKeyword,
        "use" => TokenKind.UseKeyword,
        "pub" => TokenKind.PubKeyword,
        "test" => TokenKind.TestKeyword,
        "foreign" => TokenKind.ForeignKeyword,
        "keeper" => TokenKind.KeeperKeyword,
        "lemma" => TokenKind.LemmaKeyword,
        "if" => TokenKind.IfKeyword,
        "else" => TokenKind.ElseKeyword,
        "match" => TokenKind.MatchKeyword,
        "for" => TokenKind.ForKeyword,
        "in" => TokenKind.InKeyword,
        "while" => TokenKind.WhileKeyword,
        "return" => TokenKind.ReturnKeyword,
        "break" => TokenKind.BreakKeyword,
        "continue" => TokenKind.ContinueKeyword,
        "yield" => TokenKind.YieldKeyword,
        "and" => TokenKind.AndKeyword,
        "or" => TokenKind.OrKeyword,
        "not" => TokenKind.NotKeyword,
        "requires" => TokenKind.RequiresKeyword,
        "ensures" => TokenKind.EnsuresKeyword,
        "invariant" => TokenKind.InvariantKeyword,
        "decreases" => TokenKind.DecreasesKeyword,
        "forall" => TokenKind.ForallKeyword,
        "exists" => TokenKind.ExistsKeyword,
        "assert" => TokenKind.AssertKeyword,
        "where" => TokenKind.WhereKeyword,
        "calc" => TokenKind.CalcKeyword,
        "refines" => TokenKind.RefinesKeyword,
        "mut" => TokenKind.MutKeyword,
        "owned" => TokenKind.OwnedKeyword,
        "frozen" => TokenKind.FrozenKeyword,
        "with" => TokenKind.WithKeyword,
        "parallel" => TokenKind.ParallelKeyword,
        "async" => TokenKind.AsyncKeyword,
        "await" => TokenKind.AwaitKeyword,
        "true" => TokenKind.TrueKeyword,
        "false" => TokenKind.FalseKeyword,
        "result" => TokenKind.ResultKeyword,
        "old" => TokenKind.OldKeyword,
        "value" => TokenKind.ValueKeyword,
        "_" => TokenKind.Underscore,
        _ => word.Length > 0 && char.IsAsciiLetterUpper(word[0]) ? TokenKind.TypeName : TokenKind.Name,
    };

    public static bool IsReservedWord(TokenKind kind) => kind is >= TokenKind.FnKeyword and <= TokenKind.AwaitKeyword;

    public static bool IsBuiltInName(TokenKind kind) => kind is >= TokenKind.TrueKeyword and <= TokenKind.ValueKeyword;

    public static bool IsKeyword(TokenKind kind) => IsReservedWord(kind) || IsBuiltInName(kind);

    public static bool IsOperatorOrPunctuation(TokenKind kind) => kind is >= TokenKind.Plus and <= TokenKind.CloseBrace;

    public static bool IsTextPart(TokenKind kind) =>
        kind is TokenKind.TextLiteral or TokenKind.TextStart or TokenKind.TextMiddle or TokenKind.TextEnd;

    public static bool OpensTextHole(TokenKind kind) => kind is TokenKind.TextStart or TokenKind.TextMiddle;

    public static bool ClosesTextHole(TokenKind kind) => kind is TokenKind.TextMiddle or TokenKind.TextEnd;

    public static bool ContinuesLineAfter(TokenKind kind) => kind switch
    {
        TokenKind.Greater or TokenKind.GreaterGreater or TokenKind.Question => false,
        TokenKind.CloseParen or TokenKind.CloseBracket or TokenKind.CloseBrace => false,
        TokenKind.AndKeyword or TokenKind.OrKeyword or TokenKind.NotKeyword => true,
        _ => IsOperatorOrPunctuation(kind),
    };

    public static bool ContinuesLineBefore(TokenKind kind) => kind is
        TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.InvariantKeyword or TokenKind.DecreasesKeyword
        or TokenKind.ElseKeyword or TokenKind.OpenBrace or TokenKind.Dot;

    public static string? FixedText(TokenKind kind) => kind switch
    {
        TokenKind.Underscore => "_",
        TokenKind.Plus => "+",
        TokenKind.Minus => "-",
        TokenKind.Star => "*",
        TokenKind.Slash => "/",
        TokenKind.Percent => "%",
        TokenKind.EqualEqual => "==",
        TokenKind.BangEqual => "!=",
        TokenKind.Less => "<",
        TokenKind.LessEqual => "<=",
        TokenKind.Greater => ">",
        TokenKind.GreaterEqual => ">=",
        TokenKind.Ampersand => "&",
        TokenKind.Bar => "|",
        TokenKind.Caret => "^",
        TokenKind.Tilde => "~",
        TokenKind.LessLess => "<<",
        TokenKind.GreaterGreater => ">>",
        TokenKind.DotDot => "..",
        TokenKind.Equal => "=",
        TokenKind.PlusEqual => "+=",
        TokenKind.MinusEqual => "-=",
        TokenKind.StarEqual => "*=",
        TokenKind.SlashEqual => "/=",
        TokenKind.PercentEqual => "%=",
        TokenKind.Arrow => "->",
        TokenKind.FatArrow => "=>",
        TokenKind.Question => "?",
        TokenKind.Colon => ":",
        TokenKind.Comma => ",",
        TokenKind.Dot => ".",
        TokenKind.OpenParen => "(",
        TokenKind.CloseParen => ")",
        TokenKind.OpenBracket => "[",
        TokenKind.CloseBracket => "]",
        TokenKind.OpenBrace => "{",
        TokenKind.CloseBrace => "}",
        _ when IsKeyword(kind) => KeywordText(kind),
        _ => null,
    };

    private static string KeywordText(TokenKind kind)
    {
        int index = kind - TokenKind.FnKeyword;
        return index < ReservedWords.Count ? ReservedWords[index] : BuiltInNames[kind - TokenKind.TrueKeyword];
    }
}
