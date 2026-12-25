using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record CheckedTableLine(
    SyntaxNode Node,
    TableLineKind Kind,
    string Table,
    string? Column,
    string? Parent,
    string? ParentColumn,
    IReadOnlyList<CaseSymbol> Read,
    IReadOnlyList<CaseSymbol> Change,
    TextSpan Span)
{
    public string Written => Kind switch
    {
        TableLineKind.Shared => $"shared \"{Table}\"",
        TableLineKind.Through => $"owned \"{Table}.{Column}\" through \"{Parent}.{ParentColumn}\"",
        _ => $"owned \"{Table}.{Column}\"" + Also(TableWords.Read, Read) + Also(TableWords.Change, Change),
    };

    private static string Also(string word, IReadOnlyList<CaseSymbol> roles) =>
        roles.Count == 0 ? string.Empty : $" also {word} " + string.Join(", ", roles.Select(static role => role.Name));
}
