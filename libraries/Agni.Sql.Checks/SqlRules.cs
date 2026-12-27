using System.Collections.Concurrent;
using System.Data.Common;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Sql.Checks;

public abstract class SqlRules
{
    private static readonly Dictionary<string, (string Assembly, DatabaseEngine Engine)> Providers = new Dictionary<string, (string, DatabaseEngine)>(StringComparer.Ordinal)
    {
        ["sqlite"] = ("Agni.Sqlite.Checks", DatabaseEngine.Sqlite),
        ["postgresql"] = ("Agni.Postgres.Checks", DatabaseEngine.Postgres),
        ["sqlserver"] = ("Agni.SqlServer.Checks", DatabaseEngine.SqlServer),
    };

    private static readonly ConcurrentDictionary<string, Lazy<SqlRules>> Loaded = new(StringComparer.Ordinal);

    public abstract string Kind { get; }

    public abstract DatabaseEngine Engine { get; }

    public abstract SqlEngine Running { get; }

    public string DriverPackage => Running.DriverPackage;

    public virtual bool NeedsCultures => false;

    protected internal virtual bool BracketQuotes => true;

    protected internal virtual bool EscapedBrackets => false;

    protected internal virtual bool HashOperator => false;

    protected internal virtual bool HashInIdentifier => false;

    protected internal virtual string MarkerPrefix => "@p";

    protected internal virtual string EmptyAlternative => "coalesce";

    protected internal abstract string ChangeRecordQuery { get; }

    protected internal virtual string? AdviceQuery => null;

    protected internal abstract IReadOnlyList<string> ChangeRecordSetup { get; }

    protected internal virtual string? Advice(object? answer) => null;

    protected internal virtual string? RefusedHint(Token token, Token? nextToken) => null;

    protected internal abstract string? Holds(string type, bool writing);

    protected internal virtual bool ReadsAs(string wanted, string actual) => wanted == actual;

    protected internal abstract bool PutList(List<Token> tokens, int marker, bool numbers);

    protected static string CreateChangeRecord(string text) =>
        $"create table agni_changes (at_ms bigint not null, command {text} not null, rows_changed bigint not null, changed_by {text} not null)";

    protected const string GrantChangeRecord = "grant select, insert on agni_changes to agni_app";

    internal static SqlRules For(DatabaseEngine engine) =>
        Find(Providers.FirstOrDefault(provider => provider.Value.Engine == engine).Key)
        ?? throw new ArgumentOutOfRangeException(nameof(engine));

    internal static SqlRules? Find(string? kind) =>
        kind is not null && Providers.TryGetValue(kind, out var provider)
            ? Loaded.GetOrAdd(kind, key => new Lazy<SqlRules>(() => Load(key, provider.Assembly, provider.Engine))).Value
            : null;

    private static SqlRules Load(string kind, string provider, DatabaseEngine engine)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "libraries", provider + ".dll");
        Type type = Assembly.LoadFrom(path).GetExportedTypes().Single(static type => !type.IsAbstract && typeof(SqlRules).IsAssignableFrom(type));
        return Activator.CreateInstance(type) is SqlRules rules && rules.Kind == kind && rules.Running.Kind == kind && rules.Engine == engine
            ? rules
            : throw new InvalidOperationException($"The checks in {provider} do not match their registered kind.");
    }

    internal Task<(DbConnection? Connection, LibraryFailure? Failure)> ConnectAsync(CancellationToken stop) =>
        DatabaseDriver.Connect(Running, Environment.GetEnvironmentVariable("DATABASE_URL"), stop);

    internal Task<(DatabaseShape? Shape, LibraryFailure? Failure)> DescribeAsync(
        DbConnection connection, SqlCommandText command, SqlUse use, CancellationToken stop) =>
        DatabaseStructure.DescribeGuarded(connection, Running, command.Sent, use == SqlUse.Change, command.Values, alreadyChecked: false, stop);

    protected internal enum TokenKind { Word, Quoted, Text, Number, Value, Symbol }

    protected internal readonly record struct Token(TokenKind Kind, string Text, int Depth, int Offset, int Length);

    protected static bool IsWord(Token token, string word) =>
        token.Kind == TokenKind.Word && token.Text.Equals(word, StringComparison.OrdinalIgnoreCase);
}
