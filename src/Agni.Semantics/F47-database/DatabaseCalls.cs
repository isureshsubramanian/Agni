namespace Agni.Semantics;

public sealed record DatabaseSettings(DatabaseEngine Engine, bool Changes, DatabaseDescription? Description)
{
    public bool IsDescribing { get; init; }
}

public static class DatabaseTypes
{
    public const string DatabaseName = "Database";

    public const string ErrorName = "DbError";

    public const string KindField = "kind";

    public const string MessageField = "message";

    public const string OpenName = "open_database";

    public const string BlockName = "transaction";
}
