using System.Globalization;
using System.Text.Json;
using Agni.Runtime;

namespace Agni.Web;

internal sealed class EdgeRowCheck(
    EdgeCase asked,
    EdgeRows rows,
    Func<bool, CancellationToken, Task<EdgeRun.OpenSite>> open,
    IReadOnlyList<(string Field, string Value)> secrets)
{
    private const string OwnerName = "edge-owner@example.com";

    private const string OtherName = "edge-other@example.com";

    private const long MostRows = 1000;

    private const string NoRow = "1";

    private string _reason = "no row could be made for its owner";

    public async Task<EdgeResult> RunAsync(CancellationToken cancellationToken)
    {
        for (int source = -1; source <= rows.Makers.Count; source++)
        {
            foreach (IReadOnlyList<EdgeHole> holes in rows.Holes)
            {
                (EdgeResult? result, bool made) = await TryAsync(source <= 0 ? null : rows.Makers[source - 1], source == 0, holes, cancellationToken).ConfigureAwait(false);
                if (result is not null)
                {
                    return result;
                }

                if (!made)
                {
                    break;
                }
            }
        }

        return new EdgeResult(asked.Number, EdgeResult.Skipped, 0, string.Empty, _reason);
    }

    private EdgeTable Target => rows.Tables[^1];

    private string Reached => rows.Approved ? EdgeResult.Open : EdgeResult.Failed;

    private async Task<(EdgeResult? Result, bool Made)> TryAsync(EdgeRequest? maker, bool others, IReadOnlyList<EdgeHole> holes, CancellationToken cancellationToken)
    {
        await using EdgeRun.OpenSite site = await open(true, cancellationToken).ConfigureAwait(false);
        if (site.Database is not { } database)
        {
            _reason = "the test database did not open, so there are no rows to ask for; set DATABASE_TEST_URL";
            return (null, false);
        }

        (WebTestVisitor owner, long ownerNumber) = await site.EnterAsync(rows.Owner, OwnerName, cancellationToken).ConfigureAwait(false);
        (WebTestVisitor other, long otherNumber) = await site.EnterAsync(asked.Asker, OtherName, cancellationToken).ConfigureAwait(false);
        var kept = new Dictionary<string, Dictionary<string, object?>>(StringComparer.OrdinalIgnoreCase);
        if (maker is null)
        {
            foreach (EdgeTable table in rows.Tables)
            {
                if (await InsertAsync(database, table, ownerNumber, others, kept).ConfigureAwait(false) is not { } row)
                {
                    return (null, false);
                }

                kept[table.Name] = row;
            }
        }
        else
        {
            await site.Server.AskAsync(owner, maker, cancellationToken).ConfigureAwait(false);
            if (rows.Tables.Count != 1 || await OwnRowsAsync(database, Target, ownerNumber, kept).ConfigureAwait(false) is not [.., var row])
            {
                return (null, false);
            }

            kept[Target.Name] = row;
        }

        if (Filled(asked.Request, holes, kept) is not { } request)
        {
            _reason = $"no value of the row of {Target.Name} fits the address of the route";
            return (null, true);
        }

        string[] marks = [.. Marks(kept[Target.Name], holes, ownerNumber, otherNumber)];
        string before = Text(await OwnRowsAsync(database, Target, ownerNumber, kept).ConfigureAwait(false));
        EdgeReply reply = await site.Server.AskAsync(other, request, cancellationToken).ConfigureAwait(false);
        string after = Text(await OwnRowsAsync(database, Target, ownerNumber, kept).ConfigureAwait(false));
        EdgeResult Result(string outcome, string reason) => new(asked.Number, outcome, reply.Status, EdgeJudge.Shown(reply.Text), reason)
        {
            Row = $"{Target.Name}: {Shown(kept[Target.Name])}, " + (maker is null ? "written straight into the test database" : $"made with {maker.Method} {maker.Address}"),
            Address = request.Address,
        };
        if (marks.Any(mark => EdgeJudge.Holds(reply, mark)))
        {
            return (Result(Reached, $"the answer holds a row of {Target.Name} that belongs to another person"), true);
        }

        if (before != after)
        {
            return (Result(Reached, $"the request changed the rows of {Target.Name} that belong to another person"), true);
        }

        (string outcome, string wrong) = EdgeJudge.Of(asked, reply, secrets, site.LogText());
        if (outcome != EdgeResult.Passed)
        {
            return (Result(outcome, wrong), true);
        }

        EdgeReply own = await site.Server.AskAsync(owner, request, cancellationToken).ConfigureAwait(false);
        string changed = Text(await OwnRowsAsync(database, Target, ownerNumber, kept).ConfigureAwait(false));
        if (marks.Any(mark => EdgeJudge.Holds(own, mark)) || rows.Changes && changed != before)
        {
            return (Result(EdgeResult.Passed, string.Empty), true);
        }

        _reason = marks.Length == 0 && !rows.Changes
            ? $"no column of {Target.Name} can hold a mark that would be seen in an answer"
            : !rows.Changes && own.Status < 300
            ? $"the answer to the owner of the row of {Target.Name} shows no value of that row, as when it is only a count, so nothing could be compared"
            : string.Create(CultureInfo.InvariantCulture, $"the owner of the row of {Target.Name} did not reach it with this request either (status {own.Status}), so nothing could be compared");
        return (null, true);
    }

    private async Task<Dictionary<string, object?>?> InsertAsync(AgniDatabase database, EdgeTable table, long owner, bool others, Dictionary<string, Dictionary<string, object?>> kept)
    {
        string problem = string.Empty;
        foreach ((bool required, bool plain, bool withId) in new[] { (false, false, true), (false, false, false), (true, false, true), (true, false, false), (true, true, true), (true, true, false) })
        {
            var names = new List<string>();
            var values = new DatabaseValues();
            string? first = null;
            foreach (EdgeColumn column in table.Columns)
            {
                bool isId = !column.IsOwner && column.ParentTable.Length == 0 && column.Kind == "Int" && column.Name.Equals("id", StringComparison.OrdinalIgnoreCase);
                string? usual = others ? column.Other ?? column.Plain : column.Plain;
                string? text = plain ? usual : column.Marked ?? usual;
                if (column.IsOwner)
                {
                    values.AddInt(owner);
                }
                else if (column.ParentTable.Length > 0 && kept.GetValueOrDefault(column.ParentTable)?.GetValueOrDefault(column.ParentColumn) is { } parent)
                {
                    Add(values, parent);
                }
                else if (column.ParentTable.Length > 0 || (required && column.MayBeEmpty) || (isId && !withId) || text is null)
                {
                    if (column.MayBeEmpty || (isId && !withId))
                    {
                        continue;
                    }

                    problem = $"the column {column.Name} needs a value that Agni cannot make";
                    break;
                }
                else
                {
                    Add(values, Value(column.Kind, text));
                }

                names.Add(column.Name);
                first ??= column.Name;
            }

            if (names.Count == 0 || problem.StartsWith("the column", StringComparison.Ordinal))
            {
                break;
            }

            string sent = $"insert into {Quoted(table.Name)} ({string.Join(", ", names.Select(Quoted))}) values ({string.Join(", ", names.Select((_, at) => Marker(at + 1)))})";
            DatabaseAnswer answer = await database.Change(new DatabaseCommand(sent, sent, "insert", null, [], []), values, 1).ConfigureAwait(false);
            if (answer.Failed)
            {
                problem = answer.FailureMessage;
                continue;
            }

            return await OwnRowsAsync(database, table, owner, kept).ConfigureAwait(false) is [.., var written] ? written : null;
        }

        _reason = $"no row could be written into {table.Name} for its owner: {problem.TrimEnd('.')}";
        return null;
    }

    private async Task<IReadOnlyList<Dictionary<string, object?>>?> OwnRowsAsync(AgniDatabase database, EdgeTable table, long owner, Dictionary<string, Dictionary<string, object?>> kept)
    {
        EdgeColumn[] read = [.. table.Columns.Where(static column => column.IsRead)];
        EdgeColumn? key = table.Key ?? read.FirstOrDefault(static column => column.Marked is not null);
        object? wanted = key is null ? null
            : key.IsOwner ? owner
            : key.IsLink ? kept.GetValueOrDefault(key.ParentTable)?.GetValueOrDefault(key.ParentColumn)
            : Value(key.Kind, key.Marked!);
        if (key is null || wanted is null)
        {
            _reason = $"the row of {table.Name} cannot be found again";
            return null;
        }

        string sent = $"select {string.Join(", ", read.Select(column => Quoted(column.Name)))} from {Quoted(table.Name)} where {Quoted(key.Name)} = {Marker(1)}";
        var values = new DatabaseValues();
        Add(values, wanted);
        DatabaseAnswer answer = await database.Read(new DatabaseCommand(sent, sent, "select", null, [], [.. read.Select(static column => column.Name + ":" + column.Kind + "?")]), values, MostRows).ConfigureAwait(false);
        if (answer.Failed)
        {
            _reason = $"the rows of {table.Name} could not be read back: {answer.FailureMessage.TrimEnd('.')}";
            return null;
        }

        return [.. answer.Rows.Select(row => read.Select((column, at) => KeyValuePair.Create(column.Name, row[at])).ToDictionary(StringComparer.OrdinalIgnoreCase))];
    }

    private static IEnumerable<string> Marks(Dictionary<string, object?> row, IReadOnlyList<EdgeHole> holes, long owner, long other)
    {
        foreach ((string name, object? value) in row)
        {
            if (holes.Any(hole => hole.Column.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            switch (value)
            {
                case string text when text.Contains(EdgePlan.Mark, StringComparison.Ordinal):
                    yield return text;
                    break;
                case long number when number >= EdgePlan.FirstMarkNumber && number != owner && number != other:
                    yield return number.ToString(CultureInfo.InvariantCulture);
                    break;
                default:
                    break;
            }
        }
    }

    private static EdgeRequest? Filled(EdgeRequest request, IReadOnlyList<EdgeHole> holes, Dictionary<string, Dictionary<string, object?>> kept)
    {
        string address = request.Address;
        string body = request.Body;
        foreach (EdgeHole hole in holes)
        {
            string? json = hole.Table.Length == 0 ? NoRow : kept.GetValueOrDefault(hole.Table)?.GetValueOrDefault(hole.Column) switch
            {
                long number => number.ToString(CultureInfo.InvariantCulture),
                string text => JsonSerializer.Serialize(text),
                _ => null,
            };
            if (json is null)
            {
                return null;
            }

            string word = Uri.EscapeDataString(json[0] == '"' ? JsonSerializer.Deserialize<string>(json)! : json);
            address = address.Replace(hole.Token, word, StringComparison.Ordinal);
            body = body.Replace("\"" + hole.Token + "\"", json, StringComparison.Ordinal).Replace(hole.Token, word, StringComparison.Ordinal);
        }

        return request with { Address = address, Body = body };
    }

    private string Quoted(string name) => rows.Engine == "sqlserver" ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]" : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    private string Marker(int number) => string.Create(CultureInfo.InvariantCulture, $"{(rows.Engine == "postgresql" ? "$" : "@p")}{number}");

    private static object Value(string kind, string text) => kind switch
    {
        "Int" => long.Parse(text, CultureInfo.InvariantCulture),
        "Float" => double.Parse(text, CultureInfo.InvariantCulture),
        "Bool" => text == "true",
        _ => text,
    };

    private static void Add(DatabaseValues values, object value)
    {
        switch (value)
        {
            case long number:
                values.AddInt(number);
                break;
            case double number:
                values.AddFloat(number);
                break;
            case bool flag:
                values.AddBool(flag);
                break;
            default:
                values.AddText((string)value);
                break;
        }
    }

    private static string Text(IReadOnlyList<Dictionary<string, object?>>? found) =>
        found is null ? string.Empty : string.Join("\n", found.Select(static row => EdgePlan.Write(row)).Order(StringComparer.Ordinal));

    private static string Shown(Dictionary<string, object?> row) =>
        string.Join(", ", row.Select(static pair => pair.Key + " = " + EdgePlan.Write(pair.Value)));
}
