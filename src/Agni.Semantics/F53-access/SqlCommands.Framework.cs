namespace Agni.Semantics;

public static partial class SqlCommands
{
    private static readonly HashSet<string> Unnamed = new(StringComparer.OrdinalIgnoreCase)
    {
        "query_to_xml", "query_to_xmlschema", "query_to_xml_and_xmlschema", "cursor_to_xml", "cursor_to_xmlschema",
        "table_to_xml", "table_to_xmlschema", "table_to_xml_and_xmlschema", "schema_to_xml", "schema_to_xmlschema", "schema_to_xml_and_xmlschema",
        "database_to_xml", "database_to_xmlschema", "database_to_xml_and_xmlschema", "ts_stat", "ts_rewrite",
        "crosstab", "crosstab2", "crosstab3", "crosstab4", "connectby", "xpath_table", "dblink", "dblink_exec", "dblink_open", "dblink_send_query",
        "dblink_build_sql_insert", "dblink_build_sql_update", "dblink_build_sql_delete",
        "pg_stats", "pg_statistic", "pg_stats_ext", "pg_stats_ext_exprs", "pg_statistic_ext_data",
    };

    public static IReadOnlySet<string> ReachingFramework(IReadOnlyList<DatabaseDefinition> definitions, DatabaseEngine engine)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        var reaching = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int before;
        do
        {
            before = reaching.Count;
            foreach (DatabaseDefinition definition in definitions)
            {
                string shown = Key(definition.Schema, definition.Name, definition.IsFunction);
                if (!reaching.Contains(shown) && Reaches(definition, engine, reaching))
                {
                    reaching.Add(shown);
                    if (definition.IsVisible)
                    {
                        reaching.Add(Key(null, definition.Name, definition.IsFunction));
                    }
                }
            }
        }
        while (reaching.Count > before);
        return reaching;
    }

    public static string? NameIn(string written, DatabaseEngine engine, IReadOnlySet<string> names)
    {
        ArgumentNullException.ThrowIfNull(written);
        ArgumentNullException.ThrowIfNull(names);
        return NameIn(Split(written, engine).Tokens, engine, names, null);
    }

    private static string Key(string? schema, string name, bool isFunction) => (schema is null ? string.Empty : schema + ".") + name + (isFunction ? "(" : string.Empty);

    private static bool Reaches(DatabaseDefinition definition, DatabaseEngine engine, HashSet<string> reaching)
    {
        if (definition.Text is not { } rest)
        {
            return true;
        }

        while (true)
        {
            (List<Token> tokens, SqlProblem? problem) = Split(rest, engine);
            if (FrameworkNameIn(tokens, engine) is not null || NameIn(tokens, engine, reaching, engine == DatabaseEngine.SqlServer ? definition.Schema : null) is not null)
            {
                return true;
            }

            if (problem is null)
            {
                return false;
            }

            rest = rest[Math.Min(rest.Length, problem.Offset + Math.Max(1, problem.Length))..];
        }
    }

    private static string? NameIn(List<Token> tokens, DatabaseEngine engine, IReadOnlySet<string> names, string? home)
    {
        for (int i = 0; i < tokens.Count; i++)
        {
            if ((tokens[i].Kind == TokenKind.Text && engine != DatabaseEngine.Sqlite) || (i > 0 && IsWord(tokens[i - 1], "as")) || WrittenName(tokens, i) is not { } name)
            {
                continue;
            }

            string? schema = i > 1 && IsSymbol(tokens[i - 1], ".") ? WrittenName(tokens, i - 2) : null;
            bool called = i + 1 < tokens.Count && IsSymbol(tokens[i + 1], "(");
            if (Hidden(schema) || (schema is null && home is not null && Hidden(home)))
            {
                return name;
            }

            bool Hidden(string? place) => names.Contains(Key(place, name, isFunction: false)) || (called && names.Contains(Key(place, name, isFunction: true)));
        }

        return null;
    }

    private static string? WrittenName(List<Token> tokens, int at)
    {
        Token token = tokens[at];
        if (token.Kind is not (TokenKind.Quoted or TokenKind.Text))
        {
            return token.Kind == TokenKind.Word ? token.Text : null;
        }

        string close = token.Text[^1..];
        string name = token.Text[1..^1].Replace(close + close, close, StringComparison.Ordinal);
        return token.Kind == TokenKind.Quoted ? Unescaped(tokens, at, name) : name;
    }

    private static string? FrameworkNameIn(List<Token> tokens, DatabaseEngine engine)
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

            if (engine != DatabaseEngine.Sqlite && token.Kind != TokenKind.Text && WrittenName(tokens, i) is { } used
                && (engine == DatabaseEngine.Postgres ? Unnamed.Contains(used) : used.Equals("dm_db_stats_histogram", StringComparison.OrdinalIgnoreCase)))
            {
                return used;
            }
        }

        return null;
    }

    private static string? FrameworkQuoted(List<Token> tokens, int at)
    {
        string name = Unescaped(tokens, at, tokens[at].Text[1..^1]);
        return FrameworkTables.IsFramework(name) ? name : null;
    }

    private static string Unescaped(List<Token> tokens, int at, string name)
    {
        if (at >= 2 && IsSymbol(tokens[at - 1], "&") && IsWord(tokens[at - 2], "u"))
        {
            char mark = at + 2 < tokens.Count && IsWord(tokens[at + 1], "uescape") && tokens[at + 2] is { Kind: TokenKind.Text, Text.Length: 3 } chosen ? chosen.Text[1] : '\\';
            return FrameworkTables.Decoded(name, mark);
        }

        return name;
    }
}
