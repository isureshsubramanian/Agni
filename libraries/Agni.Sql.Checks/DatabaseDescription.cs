namespace Agni.Sql.Checks;

public sealed record DescribedColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DescribedCommand(string Written, SqlUse Use, IReadOnlyList<string> Values, IReadOnlyList<DescribedColumn> Columns)
{
    public string Sent { get; init; } = string.Empty;
}

public sealed partial record DatabaseDescription(DatabaseEngine Engine, bool HasChangeRecord, IReadOnlyList<DescribedCommand> Commands)
{
    public const string FileName = "agni.database.json";

    public static string KindName(DatabaseEngine engine) => SqlRules.For(engine).Kind;

    public static DatabaseEngine? EngineNamed(string? kind) => SqlRules.Find(kind)?.Engine;

    public DescribedCommand? Find(string written, SqlUse use) =>
        Commands.FirstOrDefault(c => c.Use == use && string.Equals(c.Written, written, StringComparison.Ordinal));
}
