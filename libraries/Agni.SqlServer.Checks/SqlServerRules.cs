using Agni.CheckedText;
using Agni.Sql;
using Agni.Sql.Checks;

namespace Agni.SqlServer.Checks;

public sealed class SqlServerRules : SqlRules, IHandleOpening
{
    public override string Kind => "sqlserver";

    public override DatabaseEngine Engine => DatabaseEngine.SqlServer;

    public override SqlEngine Running => SqlServerEngine.Instance;

    public string ModuleName => "sqlserver";

    public string OpenName => "open";

    public string HandlePackage => "Agni.Sql";

    public HandleSetting RequiredSetting => new("kind", Kind);

    public override bool NeedsCultures => true;
    protected override bool EscapedBrackets => true;
    protected override bool HashInIdentifier => true;
    protected override string EmptyAlternative => "isnull";
    protected override string? AdviceQuery => "select is_read_committed_snapshot_on from sys.databases where database_id = db_id()";
    protected override string? Advice(object? answer) => answer is false
        ? "Ask the database owner to switch on READ_COMMITTED_SNAPSHOT so readers do not wait for changes." : null;
    protected override string ChangeRecordQuery => "select 1 where object_id('agni_changes', 'U') is not null";
    protected override IReadOnlyList<string> ChangeRecordSetup => [CreateChangeRecord("nvarchar(max)"),
        "create user agni_app for login agni_app", GrantChangeRecord, "grant showplan to agni_app"];
    protected override string? RefusedHint(Token token, Token? nextToken) =>
        IsWord(token, "nolock") || IsWord(token, "readuncommitted")
            ? "Remove the hint that reads unsaved changes. Use READ_COMMITTED_SNAPSHOT in the database instead."
            : IsWord(token, "readpast") ? "Remove the hint that skips rows being changed." : null;

    protected override string? Holds(string type, bool writing) => type switch
    {
        "tinyint" or "smallint" or "int" or "bigint" => "Int",
        "float" => "Float",
        "real" => writing ? "" : "Float",
        "bit" => "Bool",
        "nvarchar" => "Text",
        "varchar" => writing ? "" : "Text",
        _ => "",
    };

    protected override bool PutList(List<Token> tokens, int marker, bool numbers)
    {
        Token token = tokens[marker];
        string type = numbers ? "bigint" : "nvarchar ( max )";
        tokens[marker] = token with { Kind = TokenKind.Word, Text = $"select value from openjson ( @p{token.Text} ) with ( value {type} '$' )" };
        return false;
    }
}
