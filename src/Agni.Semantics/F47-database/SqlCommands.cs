namespace Agni.Semantics;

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

public static class SqlCommands
{
    public static (SqlCommandText? Command, SqlProblem? Problem) Check(string written, SqlUse use, DatabaseEngine engine, IReadOnlyDictionary<int, bool>? listsOfNumbers = null)
    {
        ArgumentNullException.ThrowIfNull(written);
        throw new NotSupportedException();
    }
}
