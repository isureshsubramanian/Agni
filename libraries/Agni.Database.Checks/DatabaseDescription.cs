namespace Agni.Database.Checks;

public sealed record DescribedColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DescribedCommand(string Written, SqlUse Use, IReadOnlyList<string> Values, IReadOnlyList<DescribedColumn> Columns)
{
    public string Sent { get; init; } = string.Empty;
}

public sealed partial record DatabaseDescription(DatabaseEngine Engine, bool HasChangeRecord, IReadOnlyList<DescribedCommand> Commands)
{
    public const string FileName = "agni.database.json";

    public static string KindName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => "sqlite",
        DatabaseEngine.Postgres => "postgresql",
        DatabaseEngine.SqlServer => "sqlserver",
        _ => throw new ArgumentOutOfRangeException(nameof(engine)),
    };

    public static DatabaseEngine? EngineNamed(string? kind) => kind switch
    {
        "sqlite" => DatabaseEngine.Sqlite,
        "postgresql" => DatabaseEngine.Postgres,
        "sqlserver" => DatabaseEngine.SqlServer,
        _ => null,
    };

    public DescribedCommand? Find(string written, SqlUse use) =>
        Commands.FirstOrDefault(c => c.Use == use && string.Equals(c.Written, written, StringComparison.Ordinal));
}
