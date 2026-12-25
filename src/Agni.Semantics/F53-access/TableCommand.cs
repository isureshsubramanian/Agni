using Agni.Syntax;

namespace Agni.Semantics;

internal sealed record TableCommand(CheckedFile File, SyntaxNode Call, DatabaseCall Database, SqlCommandText Text, SyntaxNode Sql)
{
    internal bool HasOwner => Text.OwnerValue is not null;

    internal List<TableRoute> Routes { get; } = [];

    internal bool Outside { get; set; }
}
