using System.Globalization;
using System.Text;

namespace Agni.Database.Checks;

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

    public static (SqlCommandText? Command, SqlProblem? Problem) Check(string written, SqlUse use, DatabaseEngine engine, IReadOnlyDictionary<int, bool>? listsOfNumbers = null)
    {
        ArgumentNullException.ThrowIfNull(written);
        (List<Token> tokens, SqlProblem? problem) = Split(written, engine);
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

        problem = CheckCommand(tokens, use, engine, out string verb);
        int values = 0;
        problem ??= CheckValues(tokens, out values);
        if (problem is not null)
        {
            return (null, problem);
        }

        var insert = SimpleInsert(tokens);
        if (listsOfNumbers is { Count: > 0 } && PutLists(tokens, engine, listsOfNumbers) is { } listProblem)
        {
            return (null, listProblem);
        }

        return (new SqlCommandText(written, Join(tokens, engine), values, verb)
        {
            InsertTable = insert.Table,
            InsertColumns = insert.Columns,
        }, null);
    }

    private static SqlProblem? CheckCommand(List<Token> tokens, SqlUse use, DatabaseEngine engine, out string verb)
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

            if (engine == DatabaseEngine.SqlServer && (IsWord(token, "nolock") || IsWord(token, "readuncommitted")))
            {
                return At(token, "Remove the hint that reads unsaved changes. Use READ_COMMITTED_SNAPSHOT in the database instead.");
            }

            if ((engine == DatabaseEngine.SqlServer && IsWord(token, "readpast"))
                || (engine == DatabaseEngine.Postgres && IsWord(token, "skip") && i + 1 < tokens.Count && IsWord(tokens[i + 1], "locked")))
            {
                return At(token, "Remove the hint that skips rows being changed.");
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
        if (ChangeVerbs.Contains(verb) && ReservedTarget(tokens, main, verb) is >= 0 and int reserved)
        {
            return At(tokens[reserved], $"'{ChangeLogTable}' is Agni's change log; a program cannot write to it directly. Read it if you need to, and let Agni record changes.");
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

    private static SqlProblem? PutLists(List<Token> tokens, DatabaseEngine engine, IReadOnlyDictionary<int, bool> lists)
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

            if (engine == DatabaseEngine.Postgres)
            {
                bool negated = i >= 3 && IsWord(tokens[i - 3], "not");
                tokens[i - 2] = tokens[i - 2] with { Text = negated ? "<> all" : "= any" };
                if (negated)
                {
                    tokens.RemoveAt(i - 3);
                    i--;
                }

                continue;
            }

            string number = token.Text;
            tokens[i] = token with
            {
                Kind = TokenKind.Word,
                Text = engine == DatabaseEngine.SqlServer
                    ? $"select value from openjson ( @p{number} ) with ( value {(numbers ? "bigint" : "nvarchar ( max )")} '$' )"
                    : $"select value from json_each ( @p{number} )",
            };
        }

        return null;
    }

    private static string Join(List<Token> tokens, DatabaseEngine engine)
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
                result.Append(engine == DatabaseEngine.Postgres ? "$" : "@p");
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

    private static int ReservedTarget(List<Token> tokens, int main, string verb)
    {
        int at = main + 1;
        if (verb == "insert" && at < tokens.Count && IsWord(tokens[at], "into"))
        {
            at++;
        }
        else if (verb == "delete" && at < tokens.Count && IsWord(tokens[at], "from"))
        {
            at++;
        }

        if (at >= tokens.Count || !IsIdentifier(tokens[at]))
        {
            return -1;
        }

        int nameAt = at;
        while (at + 2 < tokens.Count && IsSymbol(tokens[at + 1], ".") && IsIdentifier(tokens[at + 2]))
        {
            at += 2;
            nameAt = at;
        }

        return Unquote(tokens[nameAt].Text).Equals(ChangeLogTable, StringComparison.OrdinalIgnoreCase) ? nameAt : -1;
    }

    private static string Unquote(string text) =>
        text.Length >= 2 && ((text[0] == '"' && text[^1] == '"') || (text[0] == '`' && text[^1] == '`') || (text[0] == '[' && text[^1] == ']'))
            ? text[1..^1]
            : text;

    private static bool IsChange(Token token) => token.Kind == TokenKind.Word && ChangeVerbs.Contains(token.Text);

    private static bool IsWord(Token token, string word) =>
        token.Kind == TokenKind.Word && token.Text.Equals(word, StringComparison.OrdinalIgnoreCase);

    private static bool IsSymbol(Token token, string symbol) => token.Kind == TokenKind.Symbol && token.Text == symbol;

    private static SqlProblem At(Token token, string message) => new(message, token.Offset, token.Length);
}
