using System.Globalization;
using System.Text.Json.Nodes;
using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;

namespace Agni.Cli;

internal sealed class EdgeRowPlans(EdgeProgram program, EdgeValues values)
{
    private const string People = "agni_people";

    private const int MostDepth = 5;

    private const int MostMakers = 3;

    private const int MostWays = 4;

    public (IReadOnlyList<(string Name, EdgeCase Case)> Made, IReadOnlyList<EdgeSkip> Skipped) Of(RouteFacts route, string name, EdgeAccess access, EdgeCall valid)
    {
        var made = new List<(string, EdgeCase)>();
        var skipped = new List<EdgeSkip>();
        foreach (RouteTable used in route.Tables)
        {
            string what = "another person asks for the rows of " + used.Table;
            if (program.TableLines.FirstOrDefault(line => Same(line.Table, used.Table)) is not { } line)
            {
                continue;
            }

            string? reason = null;
            if (program.Structure is not { } structure)
            {
                reason = "the saved database description has no tables; run agni database check";
            }
            else if (line.Kind == TableLineKind.Shared)
            {
                if (structure.Tables.FirstOrDefault(table => Same(table.Name, used.Table)) is not { View: false } table || PersonColumn(table) is null && ParentOfPerson(structure, table.Name, 0) is null)
                {
                    continue;
                }

                reason = access.LetsEveryoneSignedIn ? null : "the table is shared and only people with a role may ask";
            }

            IReadOnlyList<string> also = AlsoOf(line, route.Method == "GET");
            if (reason is null && access.Right(also) is null)
            {
                reason = "every role that may ask may also reach the rows of other people";
            }

            List<EdgeTable>? tables = null;
            if (reason is null)
            {
                tables = [];
                reason = Add(tables, used.Table, 0);
            }

            if (reason is not null || tables is null || access.Right(also) is not { } other)
            {
                skipped.Add(new EdgeSkip(name, what, reason ?? "nobody may ask"));
                continue;
            }

            EdgeAsker owner = other.SignedIn ? other : new EdgeAsker(program.Accounts is not null, [], false);
            if (!owner.SignedIn)
            {
                skipped.Add(new EdgeSkip(name, what, "nobody can sign in to this program, so no row has an owner"));
                continue;
            }

            (EdgeRequest request, IReadOnlyList<IReadOnlyList<EdgeHole>> holes) = Ways(route, valid, tables);
            var rows = new EdgeRows(CoreDatabaseNames.Engine(program.Database!.Engine), tables, holes, Makers(used.Table), owner, route.Method != "GET")
            {
                Approved = line.Kind == TableLineKind.Shared && !program.UnapprovedTables.Contains(used.Table),
            };
            made.Add((what, new EdgeCase(0, other, request, EdgeWanted.Sound, true) { Rows = rows }));
        }

        return (made, skipped);
    }

    private IReadOnlyList<string> AlsoOf(CheckedTableLine line, bool reads)
    {
        CheckedTableLine at = line;
        for (int depth = 0; depth < MostDepth && at.Kind == TableLineKind.Through && program.TableLines.FirstOrDefault(parent => Same(parent.Table, at.Parent)) is { } parent; depth++)
        {
            at = parent;
        }

        return [.. (reads ? at.Read.Concat(at.Change) : at.Change).Select(static role => role.Name)];
    }

    private string? Add(List<EdgeTable> tables, string name, int depth)
    {
        if (tables.Any(table => Same(table.Name, name)))
        {
            return null;
        }

        if (depth > MostDepth)
        {
            return "the tables that " + name + " needs are nested too deeply";
        }

        if (program.Structure!.Tables.FirstOrDefault(table => Same(table.Name, name)) is not { } table)
        {
            return "the saved database description does not hold the table " + name;
        }

        if (table.View)
        {
            return name + " is a view, so no row can be written into it";
        }

        CheckedTableLine? line = program.TableLines.FirstOrDefault(found => Same(found.Table, name));
        string? owner = line?.Kind switch
        {
            TableLineKind.Owned => line.Column,
            TableLineKind.Shared => PersonColumn(table),
            _ => null,
        };
        string? parentKey = owner is null && line?.Kind == TableLineKind.Shared ? ParentOfPerson(program.Structure, name, 0) : null;
        var columns = new List<EdgeColumn>();
        foreach (DescribedColumn column in table.Fields)
        {
            (string Parent, string Column)? link = line is { Kind: TableLineKind.Through } && Same(line.Column, column.Name)
                ? (line.Parent!, line.ParentColumn!)
                : program.Structure.ForeignKeys.FirstOrDefault(key => Same(key.Table, name) && key.Columns.Count == 1 && Same(key.Columns[0], column.Name)) is { ParentColumns: [var only] } found ? (found.Parent, only) : null;
            bool owns = Same(owner, column.Name) || link is { } person && Same(person.Parent, People);
            if (!owns && link is { } parent && !Same(parent.Parent, name) && Add(tables, parent.Parent, depth + 1) is { } problem)
            {
                return problem;
            }

            string kind = EdgeFacts.ColumnKind(program.Database!.Engine, column.Type);
            (string? marked, string? plain, string? other) = Values(name, column.Name, kind, depth * 1000 + columns.Count);
            columns.Add(new EdgeColumn(column.Name, kind, column.MayBeEmpty)
            {
                IsOwner = owns,
                IsLink = !owns && (line is { Kind: TableLineKind.Through } && Same(line.Column, column.Name) || Same(parentKey, column.Name)),
                ParentTable = owns || link is null ? string.Empty : link.Value.Parent,
                ParentColumn = owns || link is null ? string.Empty : link.Value.Column,
                Marked = marked,
                Plain = plain,
                Other = other,
            });
        }

        tables.Add(new EdgeTable(table.Name, columns));
        return null;
    }

    private (string? Marked, string? Plain, string? Other) Values(string table, string column, string kind, int number)
    {
        string mark = EdgePlan.Mark + "-" + table + "-" + column;
        AgniType[] types = [.. EdgeFacts.FieldTypes(program.Files, column)];
        switch (kind)
        {
            case "Int":
                long large = EdgePlan.FirstMarkNumber + 7919L * number + table.Sum(static letter => letter) + 1;
                RangeTypeSymbol[] ranges = [.. types.Select(static type => type.Range).OfType<RangeTypeSymbol>().Where(static range => range.Base.Plain.Kind == TypeKind.IntType)];
                return (ranges.All(range => values.Holds(range, large) == true) ? large.ToString(CultureInfo.InvariantCulture) : null,
                    ranges.Length > 0 ? Word(ranges[0].Type) : "1", ranges.Length > 0 ? OtherWord(ranges[0].Type) : "2");
            case "Text":
                AgniType? held = types.FirstOrDefault(static type => type.Kind is TypeKind.CheckedText or TypeKind.Range or TypeKind.Choice);
                if (held is null)
                {
                    return (mark, EdgeValues.PlainText, null);
                }

                if (held is { Kind: TypeKind.CheckedText })
                {
                    string? checkedMark = new[] { mark + "@example.com", "/" + mark, "https://example.com/" + mark, mark }.FirstOrDefault(text => WebValueChecks.Fits(text, held.Name));
                    return (checkedMark, Word(held), OtherWord(held));
                }

                return (held.Range is { } text && values.Holds(text, mark) == true ? mark : null, Word(held), OtherWord(held));
            case "Float":
                return (null, "1.5", "2.5");
            case "Bool":
                return (null, "true", "false");
            case "Date":
                return (null, "2026-12-25", EdgeValues.OtherDay);
            case "Moment" or "DateTime":
                return (null, "2026-12-25T10:30:00Z", EdgeValues.OtherMoment);
            default:
                return (null, null, null);
        }
    }

    private string? Word(AgniType type) => Written(() => values.Valid(type));

    private string? OtherWord(AgniType type) => Written(() => values.OtherThanValid(type));

    private static string? Written(Func<JsonNode?> make)
    {
        try
        {
            return make() is { } made ? EdgeSource.Word(made) : null;
        }
        catch (EdgeUnknownException)
        {
            return null;
        }
    }

    private static (EdgeRequest Request, IReadOnlyList<IReadOnlyList<EdgeHole>> Holes) Ways(RouteFacts route, EdgeCall valid, List<EdgeTable> tables)
    {
        EdgeCall call = valid;
        var places = new List<(string Token, IReadOnlyList<(string Table, string Column)> Choices)>();
        string Token() => string.Create(CultureInfo.InvariantCulture, $"agni-hole-{places.Count + 1}-x");
        bool onlyOne = route.Inputs.Count(static input => input.Source == WebInputSource.Path) == 1;
        foreach (RouteInputFacts input in route.Inputs.Where(static input => input.Source is WebInputSource.Path or WebInputSource.Query))
        {
            IReadOnlyList<(string, string)> choices = Choices(input.Name, tables, onlyOne && input.Source == WebInputSource.Path);
            if (choices.Count > 0)
            {
                string token = Token();
                call = call.With(input.Name, JsonValue.Create(token));
                places.Add((token, choices));
            }
            else if (input.Source == WebInputSource.Query && !input.Required)
            {
                call = call.Without(input.Name);
            }
            else if (input.Source == WebInputSource.Query && input.Type.Kind == TypeKind.Text)
            {
                call = call.With(input.Name, JsonValue.Create(EdgePlan.Mark));
            }
        }

        if (route.Body is { } body && valid.Values[body.Name] is JsonObject whole)
        {
            var changed = (JsonObject)whole.DeepClone();
            foreach (string field in whole.Select(static pair => pair.Key).Where(static field => Same(field, "id") || field.EndsWith("_id", StringComparison.OrdinalIgnoreCase)))
            {
                IReadOnlyList<(string, string)> choices = Choices(field, tables, any: false) is { Count: > 0 } named ? named : Choices("id", tables, any: false);
                if (choices.Count > 0)
                {
                    string token = Token();
                    changed[field] = token;
                    places.Add((token, choices));
                }
            }

            call = call.With(body.Name, changed);
        }

        int ways = Math.Clamp(places.Select(static place => place.Choices.Count).DefaultIfEmpty(1).Max(), 1, MostWays);
        EdgeHole Filled(int place, int way)
        {
            (string table, string column) = places[place].Choices[Math.Min(way, places[place].Choices.Count - 1)];
            return new EdgeHole(places[place].Token, table, column);
        }

        bool sameRow = places.Count is > 1 and <= MostWays && places.Select(static place => place.Choices[0]).Distinct().Count() < places.Count;
        IEnumerable<int> alone = sameRow ? Enumerable.Range(0, places.Count) : [];
        return (call.Request(),
        [
            .. Enumerable.Range(0, ways).Select(way => (IReadOnlyList<EdgeHole>)[.. places.Select((_, place) => Filled(place, way))]),
            .. alone.Select(only => (IReadOnlyList<EdgeHole>)[.. places.Select((place, at) => at == only ? Filled(at, 0) : new EdgeHole(place.Token, string.Empty, string.Empty))]),
        ]);
    }

    private static IReadOnlyList<(string Table, string Column)> Choices(string name, List<EdgeTable> tables, bool any)
    {
        EdgeTable target = tables[^1];
        var found = new List<(string, string)>();
        void Take(EdgeTable table, Func<EdgeColumn, bool> fits) =>
            found.AddRange(table.Columns.Where(column => column.IsRead && fits(column)).Select(column => (table.Name, column.Name)));
        if (Same(name, "id"))
        {
            Take(target, static column => Same(column.Name, "id"));
        }
        else
        {
            Take(target, column => Same(column.Name, name));
            if (name.EndsWith("_id", StringComparison.OrdinalIgnoreCase))
            {
                string word = name[..^3];
                foreach (EdgeTable table in tables.AsEnumerable().Reverse().Where(table => table.Name.StartsWith(word, StringComparison.OrdinalIgnoreCase)))
                {
                    Take(table, static column => Same(column.Name, "id"));
                }
            }
        }

        if (any)
        {
            Take(target, static column => Same(column.Name, "id"));
            Take(target, static column => column.IsLink || column.ParentTable.Length > 0);
            Take(target, static column => column.IsOwner);
            Take(target, static column => column.Marked is not null);
        }

        return [.. found.Distinct()];
    }

    private IReadOnlyList<EdgeRequest> Makers(string table)
    {
        var marked = new EdgeValues(program.Files) { TextMark = EdgePlan.Mark + "-" + table + "-made" };
        var found = new List<EdgeRequest>();
        foreach (RouteFacts route in program.Facts.Routes.Where(route => route.Method == "POST" && !route.HasUpload && route.Tables.Any(used => Same(used.Table, table))
            && route.Inputs.All(static input => input.Source != WebInputSource.Path)))
        {
            try
            {
                found.Add(new EdgeCall(route, marked).Request());
            }
            catch (EdgeUnknownException)
            {
                continue;
            }
        }

        return [.. found.Take(MostMakers)];
    }

    private string? ParentOfPerson(OwnerDatabaseStructure structure, string table, int depth) =>
        depth > MostDepth ? null
            : structure.ForeignKeys.FirstOrDefault(key => Same(key.Table, table) && key.Columns.Count == 1 && !Same(key.Parent, table)
                && program.TableLines.FirstOrDefault(line => Same(line.Table, key.Parent)) is { } parent
                && (parent.Kind != TableLineKind.Shared
                    || structure.Tables.FirstOrDefault(found => Same(found.Name, key.Parent)) is { } held && PersonColumn(held) is not null
                    || ParentOfPerson(structure, key.Parent, depth + 1) is not null))?.Columns[0];

    private static string? PersonColumn(OwnerTable table) => table.Fields.FirstOrDefault(static column => EdgeFacts.NamesPerson(column.Name) && !column.Name.Contains("name", StringComparison.OrdinalIgnoreCase))?.Name;

    private static bool Same(string? one, string? other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);
}
