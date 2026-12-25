using System.Text.RegularExpressions;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed record RouteTable(string Table, string Line);

public static partial class RouteTables
{
    public const string NoLine = "no line";

    [GeneratedRegex("""\b(?:from|join|into|update)\s+["\[`]?([A-Za-z_][A-Za-z0-9_]*)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Named();

    public static IReadOnlyDictionary<CheckedRoute, IReadOnlyList<RouteTable>> Of(IReadOnlyList<CheckedFile> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        CheckedFile[] running = [.. files.Where(static file => !ProofCode.IsProofFile(file.Tree.File.Path))];
        CheckedTableLine[] lines = [.. running.SelectMany(static file => file.TableLines)];
        DatabaseSettings? settings = running.Select(static file => file.DatabaseSettings).FirstOrDefault(static found => found is not null);
        OwnerDatabaseStructure? structure = settings?.Description is { } description && description.Engine == settings.Engine ? description.Structure : null;
        var reach = new TableReach(running);
        var inBody = new Dictionary<SyntaxNode, List<string>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedFile file in running)
        {
            foreach ((SyntaxNode call, DatabaseCall database) in file.DatabaseCalls)
            {
                if (database.Command is not { } command || reach.BodyOf(file, call) is not { } body)
                {
                    continue;
                }

                if (!inBody.TryGetValue(body, out List<string>? tables))
                {
                    inBody[body] = tables = [];
                }

                tables.AddRange(structure is not null
                    ? OwnerSqlTables.Used(command.Written, settings!.Engine, structure)
                    : Named().Matches(command.Written).Select(static match => match.Groups[1].Value));
            }
        }

        var found = new Dictionary<CheckedRoute, IReadOnlyList<RouteTable>>(ReferenceEqualityComparer.Instance);
        foreach (CheckedRoute route in running.SelectMany(static file => file.Routes))
        {
            found[route] = [.. reach.From(route.Declaration)
                .SelectMany(body => inBody.GetValueOrDefault(body) ?? [])
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase)
                .Select(table => new RouteTable(table.ToLowerInvariant(), LineOf(table, lines)))];
        }

        return found;
    }

    private static string LineOf(string table, CheckedTableLine[] lines) =>
        lines.FirstOrDefault(line => string.Equals(line.Table, table, StringComparison.OrdinalIgnoreCase)) is { } line
            ? line.Kind switch
            {
                TableLineKind.Shared => "shared",
                TableLineKind.Through => "owned through " + line.Parent,
                _ => "owned",
            }
            : NoLine;
}
