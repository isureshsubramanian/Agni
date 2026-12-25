using System.Globalization;

namespace Agni.Semantics;

public static partial class SqlCommands
{
    private enum TokenKind
    {
        Word,
        Quoted,
        Text,
        Number,
        Value,
        Symbol,
    }

    private readonly record struct Token(TokenKind Kind, string Text, int Depth, int Offset, int Length);

    private static (List<Token> Tokens, SqlProblem? Problem) Split(string sql, DatabaseEngine engine)
    {
        List<Token> tokens = [];
        int nul = sql.IndexOf('\0');
        if (nul >= 0)
        {
            return (tokens, new SqlProblem("Remove the null character.", nul, 1));
        }

        Stack<(char Closer, int Offset)> groups = new();
        int i = 0;
        while (i < sql.Length)
        {
            char c = sql[i];
            if (c is ' ' or '\t' or '\n' or '\r')
            {
                i++;
                continue;
            }

            if (char.IsControl(c) || (c > 127 && !char.IsLetter(c) && !char.IsSurrogate(c)))
            {
                return (tokens, new SqlProblem("Remove the unusual character outside quotes.", i, 1));
            }

            char next = i + 1 < sql.Length ? sql[i + 1] : '\0';
            if (c == '-' && next == '-')
            {
                int end = sql.IndexOf('\n', i);
                end = end < 0 ? sql.Length : end;
                int unusual = sql.AsSpan(i, end - i).TrimEnd('\r').IndexOfAny('\r', '\u2028', '\u2029');
                if (unusual >= 0)
                {
                    return (tokens, new SqlProblem("Use a normal line break in the comment.", i + unusual, 1));
                }

                i = end;
                continue;
            }

            if (c == '/' && next == '*')
            {
                int end = sql.IndexOf("\u002A/", i + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    return (tokens, new SqlProblem("Close the comment with \u002A/.", i, 2));
                }

                int nested = sql.AsSpan(i + 2, end - i - 2).IndexOf("/\u002A");
                if (nested >= 0)
                {
                    return (tokens, new SqlProblem("Remove the comment inside the comment.", i + 2 + nested, 2));
                }

                i = end + 2;
                continue;
            }

            if (c == '\'' || c == '"' || c == '`' || (c == '[' && engine != DatabaseEngine.Postgres))
            {
                char close = c == '[' ? ']' : c;
                int end = CloseQuote(sql, i, close, c != '[' || engine == DatabaseEngine.SqlServer);
                if (end < 0)
                {
                    return (tokens, new SqlProblem("Close the quote or bracket.", i, 1));
                }

                tokens.Add(new Token(c == '\'' ? TokenKind.Text : TokenKind.Quoted, sql[i..end], groups.Count, i, end - i));
                i = end;
                continue;
            }

            if (c == '$' && OwnerMarker.At(sql, i))
            {
                tokens.Add(new Token(TokenKind.Value, OwnerMarker.Word, groups.Count, i, OwnerMarker.Length));
                i += OwnerMarker.Length;
                continue;
            }

            if (c == '$')
            {
                int end = i + 1;
                while (end < sql.Length && char.IsAsciiDigit(sql[end]))
                {
                    end++;
                }

                if (end == i + 1 || end - i > 5 || (end < sql.Length && (char.IsLetter(sql[end]) || sql[end] is '$' or '_')))
                {
                    return (tokens, new SqlProblem("Write a value marker with a dollar sign and up to four digits.", i, end - i));
                }

                tokens.Add(new Token(TokenKind.Value, sql[(i + 1)..end].TrimStart('0') is { Length: > 0 } n ? n : "0", groups.Count, i, end - i));
                i = end;
                continue;
            }

            if (c is '?' or '@' or '\\' || (c == ':' && next != ':' && !(i > 0 && sql[i - 1] == ':')))
            {
                return (tokens, new SqlProblem("Use numbered dollar markers for values.", i, 1));
            }

            if (c == '#' && engine != DatabaseEngine.Postgres)
            {
                return (tokens, new SqlProblem("Remove the number sign from the command.", i, 1));
            }

            if (char.IsLetter(c) || c == '_' || char.IsSurrogate(c))
            {
                int end = i + 1;
                while (end < sql.Length && (char.IsLetterOrDigit(sql[end]) || sql[end] is '_' or '$' || (sql[end] == '#' && engine == DatabaseEngine.SqlServer) || char.IsSurrogate(sql[end])))
                {
                    end++;
                }

                string word = sql[i..end];
                if (end < sql.Length && sql[end] == '\'' && !word.Equals("n", StringComparison.OrdinalIgnoreCase))
                {
                    return (tokens, new SqlProblem("Give this text as a value.", i, end - i));
                }

                tokens.Add(new Token(TokenKind.Word, word, groups.Count, i, end - i));
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(c))
            {
                int end = i + 1;
                while (end < sql.Length && (char.IsAsciiLetterOrDigit(sql[end]) || sql[end] == '.'))
                {
                    end++;
                }

                string number = sql[i..end];
                if (!double.TryParse(number, NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out _))
                {
                    return (tokens, new SqlProblem("Write a valid number.", i, end - i));
                }

                tokens.Add(new Token(TokenKind.Number, number, groups.Count, i, end - i));
                i = end;
                continue;
            }

            if (c == '(' || c == '[')
            {
                tokens.Add(new Token(TokenKind.Symbol, c.ToString(), groups.Count, i, 1));
                groups.Push((c == '(' ? ')' : ']', i));
                i++;
                continue;
            }

            if (c is ')' or ']')
            {
                if (!groups.TryPop(out var group) || group.Closer != c)
                {
                    return (tokens, new SqlProblem("Check the matching parenthesis or bracket.", i, 1));
                }
            }

            tokens.Add(new Token(TokenKind.Symbol, c.ToString(), groups.Count, i, 1));
            i++;
        }

        return (tokens, groups.TryPeek(out var opening) ? new SqlProblem("Close the parenthesis or bracket.", opening.Offset, 1) : null);
    }

    private static int CloseQuote(string sql, int start, char close, bool doubled)
    {
        int i = start + 1;
        while (i < sql.Length)
        {
            if (sql[i] == close)
            {
                if (doubled && i + 1 < sql.Length && sql[i + 1] == close)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            i++;
        }

        return -1;
    }
}
