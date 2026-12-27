using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record DatabaseSettings(DatabaseEngine Engine, bool Changes, DatabaseDescription? Description)
{
    public bool IsDescribing { get; init; }
}

public enum DatabaseCallKind
{
    Open,

    Read,

    ReadOne,

    Change,

    ChangeRead,

    ChangeMany,

    ForUser,

    WithLimit,

    Named,
}

public sealed record DatabaseCall(DatabaseCallKind Kind, SqlCommandText? Command, SyntaxNode? Database, IReadOnlyList<SyntaxNode> Values, SyntaxNode? Most, AgniType? Row)
{
    public IReadOnlyList<DatabaseField> Fields { get; init; } = [];

    public string? Package { get; init; }

    public string? Function { get; init; }
}

public sealed record DatabaseCommandUse(string Written, SqlUse Use, TextSpan Span, IReadOnlyList<string> Values, IReadOnlyList<DatabaseField>? Fields);

public static class DatabaseTypes
{
    public const string DatabaseName = "Database";

    public const string ErrorName = "DbError";

    public const string KindField = "kind";

    public const string MessageField = "message";

    public const string OpenName = "open_database";
}
