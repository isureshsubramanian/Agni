using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly List<CheckedTableLine> _tableLines = [];

    private void CheckTableLines()
    {
        foreach (TableLineSyntax line in TableLineSyntax.In(_tree.Root))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (line.IsBroken)
            {
                continue;
            }

            int before = _diagnostics.Count;
            CheckedTableLine? checkedLine = line.IsShared ? SharedLine(line) : OwnedLine(line);
            if (checkedLine is not null && _diagnostics.Count == before)
            {
                _tableLines.Add(checkedLine);
            }
        }
    }

    private CheckedTableLine? SharedLine(TableLineSyntax line)
    {
        SyntaxToken target = line.Target!;
        string text = target.Token.TextValue ?? string.Empty;
        if (!IsTableName(text))
        {
            Report(TableLineCodes.TableLineWrong, target.Span,
                $"A shared line names one saved table without a schema, as in shared \"item\"; '{text}' is not such a name.");
            return null;
        }

        return new CheckedTableLine(line.Node, TableLineKind.Shared, text, null, null, null, [], [], line.Node.Span);
    }

    private CheckedTableLine? OwnedLine(TableLineSyntax line)
    {
        SyntaxToken target = line.Target!;
        if (Split(target, "owned \"orders.customer_id\"") is not var (table, column))
        {
            return null;
        }

        if (line.Parent is { } parent)
        {
            return Split(parent, "through \"orders.id\"") is var (parentTable, parentColumn)
                ? new CheckedTableLine(line.Node, TableLineKind.Through, table, column, parentTable, parentColumn, [], [], line.Node.Span)
                : null;
        }

        var read = new List<CaseSymbol>();
        var change = new List<CaseSymbol>();
        foreach (SyntaxNode also in line.Also)
        {
            bool changes = also.Children[1] is SyntaxToken word && TextOf(word) == TableWords.Change;
            foreach (SyntaxToken token in TableLineSyntax.Roles(also))
            {
                if (TableRole(token) is not { } role)
                {
                    continue;
                }

                List<CaseSymbol> list = changes ? change : read;
                if (list.Contains(role))
                {
                    Report(TableLineCodes.TableLineRoleWrong, token.Span, $"'{role.Name}' is already named after 'also {(changes ? TableWords.Change : TableWords.Read)}'; name each role once.");
                    continue;
                }

                list.Add(role);
            }
        }

        foreach (CaseSymbol role in change.Where(role => read.Contains(role)))
        {
            Report(TableLineCodes.TableLineRoleWrong, line.Node.Span,
                $"'also change {role.Name}' already lets {role.Name} read every row, so remove {role.Name} after 'also read'.");
        }

        return new CheckedTableLine(line.Node, TableLineKind.Owned, table, column, null, null, read, change, line.Node.Span);
    }

    private (string Table, string Column)? Split(SyntaxToken written, string example)
    {
        string text = written.Token.TextValue ?? string.Empty;
        string[] parts = text.Split('.');
        if (parts is [var table, var column] && IsTableName(table) && IsTableName(column))
        {
            return (table, column);
        }

        Report(TableLineCodes.TableLineWrong, written.Span,
            parts.Length == 1 && IsTableName(text)
                ? $"Name the column that holds the owner after the table and one dot, as in {example}; '{text}' names no column."
                : $"Write the table and its column joined by one dot, each of ASCII letters, digits and _, without a schema, as in {example}; '{text}' is not written so.");
        return null;
    }

    private static bool IsTableName(string text) =>
        text.Length is > 0 and <= 128 && (char.IsAsciiLetter(text[0]) || text[0] == '_') && text.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_');

    private CaseSymbol? TableRole(SyntaxToken token)
    {
        string name = TextOf(token);
        CaseSymbol[] imported = [.. ImportedCases(name)];
        Symbol? found = FindMaker(name) ?? _fileScope.Lookup(name) ?? imported.FirstOrDefault();
        CaseSymbol[] callers = [.. imported.Prepend(found as CaseSymbol).OfType<CaseSymbol>().Where(IsCaller).DistinctBy(static made => made.Owner)];
        if (callers.Length > 1)
        {
            Report(TableLineCodes.TableLineRoleWrong, token.Span,
                $"'{name}' is a case of {JoinNames(callers.Select(static made => made.Owner.Name))}, so it is not clear which role is meant. Rename one of these cases.");
            return null;
        }

        if (found is CaseSymbol single && IsCaller(single))
        {
            return single;
        }

        Report(TableLineCodes.TableLineRoleWrong, token.Span,
            found is CaseSymbol { Fields.Count: > 0 }
                ? $"'{name}' has fields, but a role is a case without fields."
                : $"'{name}' is not a case of a choice; a role is a case without fields of the choice the route lines use for roles.");
        return null;
    }
}
