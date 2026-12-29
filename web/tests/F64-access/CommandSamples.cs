using System.Runtime.CompilerServices;
using System.Text.Json;
using Agni.Lock;
using Agni.Sql.Checks;
using AgniWeb.Data.Checks;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class CommandSamples
{
    internal static async IAsyncEnumerable<(ReviewedReadHost Host, bool Starts)> HostsAsync(ApprovedActions approved, Site site,
        string folder, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        foreach (RowProvider provider in Enum.GetValues<RowProvider>())
        {
            var (database, baseline) = CatalogInputs(approved, provider);
            string command = baseline.LibraryTexts.Single().Written;
            string contract = $$$"""{"sheetVersion":1,"functions":[],"foreign":[],"assumptionCount":0,"databaseCommands":[{"use":"read","command":{{{JsonSerializer.Serialize(command)}}}}]}""";
            string id = LocalOperations.CommandId(provider, "view", command, false);
            ReadNotice notice = new(approved.RulesId, new Dictionary<string, string> { ["view"] = id });
            string saved = database.ToText();
            ReviewedReadHost Host(Stream stream, string review) =>
                new(saved, [review], stream, static _ => throw new InvalidOperationException("Startup must not request a row."));

            var expected = new Dictionary<string, string>(StringComparer.Ordinal);
            if (provider != RowProvider.Sqlite)
            {
                expected.Add("entry", "test_policy");
            }

            var simple = await ReviewedReadService.OpenAsync(site, folder, saved, [contract],
                static (_, _, _) => throw new InvalidOperationException("No row during startup."), cancellationToken);
            Agni.TestRunner.Check.Equal(provider == RowProvider.Sqlite, simple is not null);
            foreach (var mismatch in new Dictionary<string, string>[]
            {
                new() { ["entry"] = "" },
                new(StringComparer.OrdinalIgnoreCase) { ["ENTRY"] = "other" },
                new() { ["entry"] = "test_policy", ["more"] = "unrelated" },
            })
            {
                var refused = await ReviewedReadService.OpenDatabaseAsync(site, folder, saved, [contract],
                    static (_, _) => throw new InvalidOperationException("No connection during startup."), mismatch, cancellationToken);
                Agni.TestRunner.Check.True(refused is null, "incorrect provider policy mapping");
            }

            ReviewedReadService service = await ReviewedReadService.OpenDatabaseAsync(site, folder, saved, [contract],
                static (_, _) => throw new InvalidOperationException("Startup must not call the driver."), expected, cancellationToken)
                ?? throw new InvalidDataException("Missing read service.");
            var change = await ReviewedChangeService.OpenAsync(site, folder, saved, [contract],
                static (_, _) => throw new InvalidOperationException("No change during startup."), expected, cancellationToken);
            Agni.TestRunner.Check.True(change is null, "a reviewed read cannot authorize a change");
            await using MemoryStream ready = new();
            await service.WriteReadyAsync(ready, cancellationToken);
            ready.Position = 0;
            yield return (Host(ready, contract), true);
            ready.Position = 0;
            yield return (Host(ready, "{}"), false);
            yield return (Host(Stream.Null, contract), false);
            foreach (ReadNotice wrong in new[]
            {
                notice with { RulesId = "old" },
                notice with { Commands = new Dictionary<string, string> { ["VIEW"] = id } },
                notice with { Commands = new Dictionary<string, string> { ["view"] = "old" } },
                notice with { Commands = new Dictionary<string, string> { ["view"] = id, ["more"] = id } },
            })
            {
                await using MemoryStream other = new();
                await Frame.WriteAsync(other, JsonSerializer.SerializeToUtf8Bytes(wrong, ReadJson.Default.ReadNotice), cancellationToken);
                other.Position = 0;
                yield return (Host(other, contract), false);
            }
        }
    }

    internal static (DatabaseDescription Description, Baseline Review) CatalogInputs(ApprovedActions actions, RowProvider provider)
    {
        DatabaseEngine engine = Enum.Parse<DatabaseEngine>(provider.ToString());
        string number = provider == RowProvider.Sqlite ? "INTEGER" : "bigint";
        string text = provider == RowProvider.SqlServer ? "nvarchar" : "text";
        List<DescribedCommand> inspected = [];
        HashSet<BaselineLibraryText> reviews = [];
        foreach (RowAction action in actions.Actions)
        {
            ActionSql statement = ActionSql.Describe(action, provider)!;
            SqlUse use = statement.Changes ? SqlUse.Change : SqlUse.Read;
            if (!reviews.Add(new BaselineLibraryText("Agni.Sql", statement.Text, statement.Changes)))
            {
                continue;
            }

            SqlCommandText parsed = SqlCommands.Check(statement.Text, use, engine).Command!;
            string[] types = action.Name == "rename" ? [text, number, number, number, number] : [number, number];
            inspected.Add(new DescribedCommand(statement.Text, use, types, [new("label", text, false)]) { Sent = parsed.Sent });
        }

        return (new DatabaseDescription(engine, true, inspected), new Baseline([], [], 0) { LibraryTexts = [.. reviews] });
    }
}
