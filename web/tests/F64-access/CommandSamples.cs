using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Agni.Lock;
using Agni.Sql.Checks;
using Agni.TestRunner;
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

            StartOrder order = new(site, "", folder, "", []);
            var simple = await ReviewedReadService.OpenAsync(site, folder, saved, [contract],
                static (_, values, _) => Task.FromResult<string?>(values is [12L, 1L] ? ActionSamples.Result : null), cancellationToken);
            Check.Equal(provider == RowProvider.Sqlite, simple is not null);
            if (simple is not null)
            {
                using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                limit.CancelAfter(TimeSpan.FromSeconds(5));
                Pipe requests = new();
                Pipe replies = new();
                await using Stream fromFront = requests.Reader.AsStream();
                await using Stream toFront = replies.Writer.AsStream();
                await using DataChannel channel = new(provider, replies.Reader.AsStream(), requests.Writer.AsStream());
                await simple.WriteReadyAsync(toFront, limit.Token);
                var (book, problems) = await AddressBook.StartAsync(order, new Settings(), channel.OpenAsync, limit.Token);
                Check.True(book.Reads is not null && problems.Count == 0, "standalone website and reviewed data program");
                Reply view = new(200, "") { Action = "view" };
                var found = book.Reads!.AnswerAsync(DeclarationRows.View, null, """{"id":12}""", view, limit.Token);
                var missing = book.Reads.AnswerAsync(DeclarationRows.View, null, """{"id":13}""", view, limit.Token);
                await simple.ServeOnceAsync(fromFront, toFront, limit.Token);
                await simple.ServeOnceAsync(fromFront, toFront, limit.Token);
                Check.Equal(ActionSamples.Result, (await found).Reply?.Body);
                Check.Equal(404, (await missing).Refusal?.Status);

                foreach ((bool account, string ending) in new[]
                {
                    (false, "valid"), (true, "valid"), (false, "short frame"), (true, "wrong tag"), (true, "dispose"),
                })
                {
                    Pipe calls = new();
                    Pipe answers = new();
                    await using Stream receive = calls.Reader.AsStream();
                    await using Stream respond = answers.Writer.AsStream();
                    await using DataChannel connection = new(provider, answers.Reader.AsStream(), calls.Writer.AsStream());
                    using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(limit.Token);
                    ActionReads reads = new(approved, new LocalOperations(provider, notice.Commands, connection.ExchangeAsync));
                    Task active = account ? new AccountPort(connection).ReadyAsync(stop.Token)
                        : reads.AnswerAsync(DeclarationRows.View, null, """{"id":12}""", view, stop.Token);
                    var (tag, _) = await TaggedFrame.ReadAsync(receive, limit.Token);
                    Task queued = connection.ExchangeAsync([1], stop.Token);
                    await stop.CancelAsync();
                    foreach (Task cancelled in new[] { active, queued })
                    {
                        try
                        {
                            await cancelled.WaitAsync(limit.Token);
                            Check.Fail("A cancelled request must stop waiting before the reply.");
                        }
                        catch (OperationCanceledException) when (!limit.IsCancellationRequested)
                        {
                            Check.True(cancelled.IsCanceled, ending);
                        }
                    }

                    var next = connection.ExchangeAsync([2], limit.Token);
                    Check.True(!next.IsCompleted && !calls.Reader.TryRead(out _), "only the outstanding call can be on the pipe");
                    if (ending == "valid")
                    {
                        await TaggedFrame.WriteAsync(respond, tag, new byte[] { 10 }, limit.Token);
                        var (nextTag, payload) = await TaggedFrame.ReadAsync(receive, limit.Token);
                        Check.True(payload.Span is [2], "no retry of a cancelled request");
                        await TaggedFrame.WriteAsync(respond, nextTag, new byte[] { 20 }, limit.Token);
                        Check.True((await next).Span is [20], "the next caller receives only its own answer");
                        continue;
                    }

                    if (ending == "dispose")
                    {
                        await connection.DisposeAsync().AsTask().WaitAsync(limit.Token);
                    }
                    else if (ending == "short frame")
                    {
                        await Frame.WriteAsync(respond, new byte[] { 0 }, limit.Token);
                    }
                    else
                    {
                        byte[] wrongTag = tag.ToArray();
                        wrongTag[0] ^= 1;
                        await TaggedFrame.WriteAsync(respond, wrongTag, ReadOnlyMemory<byte>.Empty, limit.Token);
                    }

                    try
                    {
                        await next;
                        Check.Fail("A damaged or closed channel cannot serve another request.");
                    }
                    catch (IOException)
                    {
                        Check.True(!calls.Reader.TryRead(out var extra) || extra.Buffer.IsEmpty, ending);
                    }
                }
            }
            foreach (var mismatch in new Dictionary<string, string>[]
            {
                new() { ["entry"] = "" },
                new(StringComparer.OrdinalIgnoreCase) { ["ENTRY"] = "other" },
                new() { ["entry"] = "test_policy", ["more"] = "unrelated" },
            })
            {
                var refused = await ReviewedReadService.OpenDatabaseAsync(site, folder, saved, [contract],
                    static (_, _) => throw new InvalidOperationException("No connection during startup."), mismatch, cancellationToken);
                Check.True(refused is null, "incorrect provider policy mapping");
            }

            ReviewedReadService service = await ReviewedReadService.OpenDatabaseAsync(site, folder, saved, [contract],
                static (_, _) => throw new InvalidOperationException("Startup must not call the driver."), expected, cancellationToken)
                ?? throw new InvalidDataException("Missing read service.");
            var change = await ReviewedChangeService.OpenAsync(site, folder, saved, [contract],
                static (_, _) => throw new InvalidOperationException("No change during startup."), expected, cancellationToken);
            Check.True(change is null, "a reviewed read cannot authorize a change");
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
                other.Position = 0;
                await using DataChannel channel = new(provider, other, Stream.Null);
                var refused = await AddressBook.StartAsync(order, new Settings(), channel.OpenAsync, cancellationToken);
                Check.True(refused.Book.Reads is null && refused.Problems.Count > 0, "standalone review mismatch");
            }
        }
    }

    internal static (DatabaseDescription Description, Baseline Review) CatalogInputs(ApprovedActions actions, RowProvider provider)
    {
        DatabaseEngine engine = Enum.Parse<DatabaseEngine>(provider.ToString());
        string number = provider == RowProvider.Sqlite ? "INTEGER" : "bigint";
        string text = provider == RowProvider.SqlServer ? "nvarchar" : "text";
        string flag = provider == RowProvider.SqlServer ? "bit" : "boolean";
        string TypeOf(Field? field) => field?.Kind switch
        {
            Field.TextKind => text,
            Field.YesNoKind => flag,
            _ => number,
        };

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
            if (action.Effect.IsTotal)
            {
                inspected.Add(new DescribedCommand(statement.Text, use, [.. Enumerable.Repeat(number, parsed.Values)],
                    [new("total", provider == RowProvider.Sqlite ? "" : number, provider == RowProvider.SqlServer)]) { Sent = parsed.Sent });
                continue;
            }

            string[] types = [.. statement.Arguments.Select(slot => TypeOf(slot.Field))];
            DescribedColumn[] columns = [.. action.Effect.Fields().Gives.Select(field => new DescribedColumn(field.Name, TypeOf(field), false))];
            inspected.Add(new DescribedCommand(statement.Text, use, types, columns) { Sent = parsed.Sent });
        }

        return (new DatabaseDescription(engine, true, inspected), new Baseline([], [], 0) { LibraryTexts = [.. reviews] });
    }
}
