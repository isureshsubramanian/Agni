using Agni.Syntax;

namespace Agni.Semantics;

public enum HandleCallKind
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

public sealed record HandleCall(HandleCallKind Kind, CheckedCommand? Command, SyntaxNode? Database, IReadOnlyList<SyntaxNode> Values, SyntaxNode? Most, AgniType? Row)
{
    public IReadOnlyList<HandleField> Fields { get; init; } = [];

    public string? Package { get; init; }

    public string? Function { get; init; }
}

public static class DatabaseTypes
{
    public const string DatabaseName = "Database";

    public const string ErrorName = "DbError";

    public const string KindField = "kind";

    public const string MessageField = "message";

    public const string OpenName = "open_database";
}
