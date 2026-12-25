namespace Agni.Semantics;

public static partial class SqlCommands
{
    private static string? FrameworkNameIn(List<Token> tokens)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            string? name = token.Kind switch
            {
                TokenKind.Word => FrameworkTables.IsFramework(token.Text) ? token.Text : null,
                TokenKind.Quoted => FrameworkQuoted(tokens, i),
                TokenKind.Text => FrameworkTables.InText(token.Text[1..^1]),
                _ => null,
            };
            if (name is not null)
            {
                return name;
            }
        }

        return null;
    }

    private static string? FrameworkQuoted(List<Token> tokens, int at)
    {
        string name = tokens[at].Text[1..^1];
        if (at >= 2 && IsSymbol(tokens[at - 1], "&") && IsWord(tokens[at - 2], "u"))
        {
            char mark = at + 2 < tokens.Count && IsWord(tokens[at + 1], "uescape") && tokens[at + 2] is { Kind: TokenKind.Text, Text.Length: 3 } chosen ? chosen.Text[1] : '\\';
            name = FrameworkTables.Decoded(name, mark);
        }

        return FrameworkTables.IsFramework(name) ? name : null;
    }
}
