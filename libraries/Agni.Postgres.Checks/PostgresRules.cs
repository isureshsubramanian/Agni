using Agni.CheckedText;
using Agni.Sql;
using Agni.Sql.Checks;

namespace Agni.Postgres.Checks;

public sealed class PostgresRules : SqlRules, IHandleOpening
{
    public override string Kind => "postgresql";

    public override DatabaseEngine Engine => DatabaseEngine.Postgres;

    public override SqlEngine Running => PostgresEngine.Instance;

    public string ModuleName => "postgres";

    public string OpenName => "open";

    public string HandlePackage => "Agni.Sql";

    public HandleSetting RequiredSetting => new("kind", Kind);

    protected override bool BracketQuotes => false;
    protected override bool HashOperator => true;
    protected override string MarkerPrefix => "$";
    protected override string ChangeRecordQuery => "select 1 where to_regclass('agni_changes') is not null";
    protected override IReadOnlyList<string> ChangeRecordSetup => [CreateChangeRecord("text"), GrantChangeRecord];
    protected override string? RefusedHint(Token token, Token? nextToken) =>
        IsWord(token, "skip") && nextToken is { } following && IsWord(following, "locked") ? "Remove the hint that skips rows being changed." : null;

    protected override string? Holds(string type, bool writing) => type switch
    {
        "smallint" or "integer" or "bigint" => "Int",
        "double precision" => "Float",
        "real" => writing ? "" : "Float",
        "boolean" => "Bool",
        "text" or "character varying" => "Text",
        _ => "",
    };

    protected override bool PutList(List<Token> tokens, int marker, bool numbers)
    {
        bool negated = marker >= 3 && IsWord(tokens[marker - 3], "not");
        tokens[marker - 2] = tokens[marker - 2] with { Text = negated ? "<> all" : "= any" };
        if (negated)
        {
            tokens.RemoveAt(marker - 3);
            return true;
        }

        return false;
    }
}
