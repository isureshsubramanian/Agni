using static Agni.Sql.Checks.SqlRules;
using System.Globalization;
using System.Text;

namespace Agni.Sql.Checks;

public enum DatabaseEngine
{
    Sqlite,

    Postgres,

    SqlServer,
}

public enum SqlUse
{
    Read,

    Change,
}

public sealed record SqlCommandText(string Written, string Sent, int Values, string Verb)
{
    public string? InsertTable { get; init; }

    public IReadOnlyList<string> InsertColumns { get; init; } = [];
}

public sealed record SqlProblem(string Message, int Offset, int Length);

public static partial class SqlCommands
{
    private static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "drop", "alter", "create", "truncate", "grant", "revoke", "deny", "exec", "execute", "call", "merge", "replace_into",
        "begin", "commit", "rollback", "savepoint", "declare", "kill", "backup", "restore", "shutdown", "dbcc", "waitfor",
        "vacuum", "pragma", "attach", "detach", "reindex", "copy", "listen", "notify", "raiserror", "throw", "while", "goto",
        "bulk", "reconfigure", "openrowset", "openquery", "opendatasource", "into_outfile", "prepare", "deallocate", "print",
    };

    private static readonly HashSet<string> ChangeVerbs = new(StringComparer.OrdinalIgnoreCase) { "insert", "update", "delete" };

    private const string ChangeLogTable = "agni_changes";

    public static (SqlCommandText? Command, SqlProblem? Problem) Check(string written, SqlUse use, DatabaseEngine engine, IReadOnlyDictionary<int, bool>? listsOfNumbers = null) =>
        Check(written, use, For(engine), listsOfNumbers);

    internal static (SqlCommandText? Command, SqlProblem? Problem) Check(string written, SqlUse use, SqlRules rules, IReadOnlyDictionary<int, bool>? listsOfNumbers = null)
    {
        ArgumentNullException.ThrowIfNull(written);
        (List<Token> tokens, SqlProblem? problem) = Split(written, rules);
        if (problem is not null)
        {
            return (null, problem);
        }

        if (tokens.Count > 0 && IsSymbol(tokens[^1], ";"))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        if (tokens.Count == 0)
        {
            return (null, new SqlProblem("Write a database command.", 0, written.Length));
        }

        problem = CheckCommand(tokens, use, rules, out string verb);
        int values = 0;
        problem ??= CheckValues(tokens, out values);
        if (problem is not null)
        {
            return (null, problem);
        }

        var insert = SimpleInsert(tokens);
        if (listsOfNumbers is { Count: > 0 } && PutLists(tokens, rules, listsOfNumbers) is { } listProblem)
        {
            return (null, listProblem);
        }

        return (new SqlCommandText(written, Join(tokens, rules), values, verb)
        {
            InsertTable = insert.Table,
            InsertColumns = insert.Columns,
        }, null);
    }

    private static SqlProblem? CheckCommand(List<Token> tokens, SqlUse use, SqlRules rules, out string verb)
    {
        string allowed = use == SqlUse.Read ? "Write a select command here." : "Write an insert, update or delete command here.";
        verb = string.Empty;
        int semicolon = tokens.FindIndex(static token => IsSymbol(token, ";"));
        if (semicolon >= 0)
        {
            return At(tokens[semicolon], "Write only one command here.");
        }

        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Kind == TokenKind.Word && Never.Contains(token.Text))
            {
                return At(token, $"'{token.Text}' is not allowed here. {allowed}");
            }

            if (use == SqlUse.Read && IsWord(token, "next") && i + 2 < tokens.Count && IsWord(tokens[i + 1], "value") && IsWord(tokens[i + 2], "for"))
            {
                return At(token, "A read cannot take the next number of a sequence, because that changes the sequence. Take it inside an insert.");
            }

            if (rules.RefusedHint(token, i + 1 < tokens.Count ? tokens[i + 1] : null) is { } hint)
            {
                return At(token, hint);
            }
        }

        int main = IsWord(tokens[0], "with")
            ? tokens.FindIndex(1, static token => token.Depth == 0 && (IsWord(token, "select") || IsChange(token)))
            : 0;
        if (main < 0 || (use == SqlUse.Read ? !IsWord(tokens[main], "select") : !IsChange(tokens[main])))
        {
            return At(tokens[Math.Max(0, main)], allowed);
        }

        if (main > 0 && (!IsSymbol(tokens[main - 1], ")") || tokens[1].Kind == TokenKind.Symbol))
        {
            return At(tokens[1], "Write each part after with as a name, as and a select in parentheses.");
        }

        verb = tokens[main].Text.ToLowerInvariant();
        if (ChangeVerbs.Contains(verb) && tokens.FindIndex(NamesChangeLog) is >= 0 and int reserved)
        {
            return At(tokens[reserved], $"'{ChangeLogTable}' is Agni's change log, so a changing command cannot name it. Read it with a select command, and let Agni record changes.");
        }

        bool sawWhere = false;
        bool sawSelect = verb == "select";
        bool sawValues = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            bool upsert = verb == "insert" && i > main && token.Depth == 0 && IsWord(token, "update") && IsWord(tokens[i - 1], "do");
            if (i != main && IsChange(token) && !upsert)
            {
                return At(token, allowed);
            }

            if (IsWord(token, "into") && (verb != "insert" || i != main + 1))
            {
                return At(token, "Remove the extra write target.");
            }

            if (i <= main || token.Depth != 0)
            {
                continue;
            }

            sawWhere |= IsWord(token, "where");
            sawValues |= IsWord(token, "values");
            if (IsWord(token, "select"))
            {
                int previous = i - 1;
                if (IsWord(tokens[previous], "all") || IsWord(tokens[previous], "distinct"))
                {
                    previous--;
                }

                bool setOperation = IsWord(tokens[previous], "union") || IsWord(tokens[previous], "intersect") || IsWord(tokens[previous], "except");
                if (!setOperation && (verb != "insert" || sawSelect || sawValues))
                {
                    return At(token, "Write only one command here.");
                }

                sawSelect = true;
            }
        }

        return verb is "update" or "delete" && !sawWhere
            ? At(tokens[main], "Add a where clause. Write where 1 = 1 to change every row.")
            : null;
    }

    private static SqlProblem? CheckValues(List<Token> tokens, out int count)
    {
        SortedDictionary<int, Token> seen = [];
        foreach (Token token in tokens)
        {
            if (token.Kind == TokenKind.Value)
            {
                seen.TryAdd(int.Parse(token.Text, CultureInfo.InvariantCulture), token);
            }
        }

        count = 0;
        foreach ((int number, Token token) in seen)
        {
            if (number != count + 1)
            {
                return At(token, number == 0 ? "Start numbering values at $1." : "Number the values in order from $1 without gaps.");
            }

            count++;
        }

        return null;
    }

    private static SqlProblem? PutLists(List<Token> tokens, SqlRules rules, IReadOnlyDictionary<int, bool> lists)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (token.Kind != TokenKind.Value || !lists.TryGetValue(int.Parse(token.Text, CultureInfo.InvariantCulture), out bool numbers))
            {
                continue;
            }

            bool placed = i >= 2 && i + 1 < tokens.Count && IsWord(tokens[i - 2], "in") && IsSymbol(tokens[i - 1], "(") && IsSymbol(tokens[i + 1], ")");
            if (!placed)
            {
                return At(token, "Put the list marker alone inside the parentheses after IN.");
            }

            if (rules.PutList(tokens, i, numbers))
            {
                i--;
            }
        }

        return null;
    }

    private static string Join(List<Token> tokens, SqlRules rules)
    {
        StringBuilder result = new();
        for (int i = 0; i < tokens.Count; i++)
        {
            Token token = tokens[i];
            if (i > 0 && !KeepTogether(tokens[i - 1], token))
            {
                result.Append(' ');
            }

            if (token.Kind == TokenKind.Value)
            {
                result.Append(rules.MarkerPrefix);
            }

            result.Append(token.Text);
        }

        return result.ToString();
    }

    private static bool KeepTogether(Token left, Token right) =>
        left.Offset + left.Length == right.Offset
        && ((left.Kind == TokenKind.Symbol && right.Kind == TokenKind.Symbol
                && OperatorCharacters.Contains(left.Text[^1]) && OperatorCharacters.Contains(right.Text[0]))
            || (IsWord(left, "n") && right.Kind == TokenKind.Text)
            || (IsSymbol(left, ".") && right.Kind == TokenKind.Number));

    private const string OperatorCharacters = "<>=!|:&#~^*%/+-";

    private static bool NamesChangeLog(Token token)
    {
        if (token.Kind is not (TokenKind.Word or TokenKind.Quoted or TokenKind.Text))
        {
            return false;
        }

        int at = 0;
        foreach (char written in token.Text)
        {
            char letter = written is >= '\uFF01' and <= '\uFF5E' ? (char)(written - 0xFEE0) : written;
            letter = char.ToLowerInvariant(letter);
            if (letter != '_' && !char.IsLetterOrDigit(letter) && !char.IsHighSurrogate(letter))
            {
                continue;
            }

            if (at == ChangeLogTable.Length || (letter != ChangeLogTable[at] && !IsUnusualLatin(letter)))
            {
                return false;
            }

            at++;
        }

        return at == ChangeLogTable.Length;
    }

    private static bool IsUnusualLatin(char letter) =>
        letter is >= '\u00AA' and <= '\u02AF' or >= '\u1D00' and <= '\u1DBF' or >= '\u1E00' and <= '\u1EFF' or >= '\u2071' and <= '\u214F' or >= '\u24B6' and <= '\u24E9'
            or >= '\u2C60' and <= '\u2C7F' or >= '\uA720' and <= '\uA7FF' or >= '\uAB30' and <= '\uAB6F' or >= '\uD800' and <= '\uDBFF';

    private static bool IsChange(Token token) => token.Kind == TokenKind.Word && ChangeVerbs.Contains(token.Text);

    private static bool IsWord(Token token, string word) =>
        token.Kind == TokenKind.Word && token.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    private static bool IsSymbol(Token token, string symbol) => token.Kind == TokenKind.Symbol && token.Text == symbol;

    private static SqlProblem At(Token token, string message) => new(message, token.Offset, token.Length);
}
