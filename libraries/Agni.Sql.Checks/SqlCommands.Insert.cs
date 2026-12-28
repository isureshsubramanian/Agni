using static Agni.Sql.Checks.SqlRules;
using System.Globalization;
using System.Text;

namespace Agni.Sql.Checks;

public static partial class SqlCommands
{
    private static (string? Table, IReadOnlyList<string> Columns) SimpleInsert(List<Token> tokens)
    {
        if (tokens.Count < 8 || !IsWord(tokens[0], "insert") || !IsWord(tokens[1], "into") || !IsIdentifier(tokens[2]))
        {
            return (null, []);
        }

        int at = 3;
        StringBuilder table = new(tokens[2].Text);
        while (at + 1 < tokens.Count && IsSymbol(tokens[at], ".") && IsIdentifier(tokens[at + 1]))
        {
            table.Append('.').Append(tokens[at + 1].Text);
            at += 2;
        }

        if (at >= tokens.Count || !IsSymbol(tokens[at++], "("))
        {
            return (null, []);
        }

        List<string> columns = [];
        while (at + 1 < tokens.Count && IsIdentifier(tokens[at]))
        {
            columns.Add(tokens[at++].Text);
            if (IsSymbol(tokens[at], ")"))
            {
                break;
            }

            if (!IsSymbol(tokens[at++], ",") || at >= tokens.Count || !IsIdentifier(tokens[at]))
            {
                return (null, []);
            }
        }

        if (columns.Count == 0 || at + 3 + (columns.Count * 2) != tokens.Count
            || !IsSymbol(tokens[at], ")") || !IsWord(tokens[at + 1], "values") || !IsSymbol(tokens[at + 2], "("))
        {
            return (null, []);
        }

        for (int column = 0; column < columns.Count; column++)
        {
            Token value = tokens[at + 3 + (column * 2)];
            string separator = column == columns.Count - 1 ? ")" : ",";
            if (value.Kind != TokenKind.Value || value.Text != (column + 1).ToString(CultureInfo.InvariantCulture)
                || !IsSymbol(tokens[at + 4 + (column * 2)], separator))
            {
                return (null, []);
            }
        }

        return (table.ToString(), columns);
    }

    private static bool IsIdentifier(Token token) => token.Kind is TokenKind.Word or TokenKind.Quoted;
}
