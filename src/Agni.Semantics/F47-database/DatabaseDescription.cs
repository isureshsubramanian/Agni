namespace Agni.Semantics;

public sealed record DescribedColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DescribedCommand(string Written, SqlUse Use, IReadOnlyList<string> Values, IReadOnlyList<DescribedColumn> Columns)
{
    public string Sent { get; init; } = string.Empty;
}

public sealed record DatabaseField(string Name, string Type);

public sealed record DatabaseDescription(DatabaseEngine Engine, bool HasChangeRecord, IReadOnlyList<DescribedCommand> Commands)
{
    public const string FileName = "agni.database.json";

    public DescribedCommand? Find(string written, SqlUse use) =>
        Commands.FirstOrDefault(c => c.Use == use && string.Equals(c.Written, written, StringComparison.Ordinal));

    public static (DatabaseDescription? Description, string? Problem) Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        throw new NotSupportedException();
    }

    public string ToText() => throw new NotSupportedException();
}

public static class DatabaseFit
{
    public static string? Problem(DescribedCommand command, DatabaseEngine engine, IReadOnlyList<string> values, IReadOnlyList<DatabaseField>? fields)
    {
        ArgumentNullException.ThrowIfNull(command);
        throw new NotSupportedException();
    }
}
