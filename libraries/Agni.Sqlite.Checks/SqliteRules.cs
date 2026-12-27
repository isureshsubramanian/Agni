using Agni.CheckedText;
using Agni.Sql;
using Agni.Sql.Checks;

namespace Agni.Sqlite.Checks;

public sealed class SqliteRules : SqlRules, IHandleOpening
{
    public override string Kind => "sqlite";

    public override DatabaseEngine Engine => DatabaseEngine.Sqlite;

    public override SqlEngine Running => SqliteEngine.Instance;

    public string ModuleName => "sqlite";

    public string OpenName => "open";

    public string HandlePackage => "Agni.Sql";

    public HandleSetting RequiredSetting => new("kind", Kind);

    protected override string? AdviceQuery => "pragma journal_mode";
    protected override string? Advice(object? answer) => answer is string mode && !mode.Equals("wal", StringComparison.OrdinalIgnoreCase)
        ? "Ask the database owner to switch SQLite to write-ahead log mode." : null;
    protected override string ChangeRecordQuery => "select 1 from sqlite_schema where type = 'table' and name = 'agni_changes' collate nocase";
    protected override IReadOnlyList<string> ChangeRecordSetup => [CreateChangeRecord("text"),
        "create trigger agni_changes_keep before delete on agni_changes begin select raise(abort, 'kept'); end",
        "create trigger agni_changes_same before update on agni_changes begin select raise(abort, 'kept'); end"];
    protected override bool ReadsAs(string wanted, string actual) => base.ReadsAs(wanted, actual) || (wanted == "Int" && actual == "Bool");

    protected override string? Holds(string type, bool writing) => type.Contains("int", StringComparison.Ordinal) ? "Int"
        : type.Contains("char", StringComparison.Ordinal) || type.Contains("text", StringComparison.Ordinal) || type.Contains("clob", StringComparison.Ordinal) ? "Text"
        : type.Contains("real", StringComparison.Ordinal) || type.Contains("floa", StringComparison.Ordinal) || type.Contains("doub", StringComparison.Ordinal) ? "Float"
        : type.StartsWith("bool", StringComparison.Ordinal) ? "Bool" : null;

    protected override bool PutList(List<Token> tokens, int marker, bool numbers)
    {
        Token token = tokens[marker];
        tokens[marker] = token with { Kind = TokenKind.Word, Text = $"select value from json_each ( @p{token.Text} )" };
        return false;
    }
}
