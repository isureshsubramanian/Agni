using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;

namespace Agni.Web.Tests.Groundwork;

internal static class RequestEndTests
{
    private static readonly string s_calculations = CompiledCode.Sample("calculations");

    private static readonly string s_waits = CompiledCode.Sample("waits");

    private static readonly string s_noSignal = CompiledCode.Sample("no_signal");

    private static readonly string s_otherWait = CompiledCode.Sample("other_wait");

    private static readonly TimeSpan s_short = TimeSpan.FromMilliseconds(150);

    [Test]
    private static async Task A_request_says_how_it_ended(CancellationToken cancellationToken)
    {
        static void Fail() => ProgramStop.Stop(StopKind.AssertFailed, new SourceLocation("a.agni", 1, 1), string.Empty);
        static Task Forever() => ContainedWork.Until(Task.Delay(Timeout.Infinite, CancellationToken.None));
        string file = Path.GetTempFileName();
        string? before = Environment.GetEnvironmentVariable(StopReport.Variable);
        Environment.SetEnvironmentVariable(StopReport.Variable, file);
        using var gone = new CancellationTokenSource();
        await gone.CancelAsync().ConfigureAwait(false);
        try
        {
            foreach ((string name, Func<Task> work, bool left, TimeSpan limit, ContainedEnding ending, bool starts) in new (string, Func<Task>, bool, TimeSpan, ContainedEnding, bool)[]
            {
                ("finished", static () => Task.CompletedTask, false, TimeSpan.FromMinutes(1), ContainedEnding.Finished, true),
                ("no limit", static () => Task.CompletedTask, false, Timeout.InfiniteTimeSpan, ContainedEnding.Finished, true),
                ("failed", static () => { Fail(); return Task.CompletedTask; }, false, TimeSpan.FromMinutes(1), ContainedEnding.CheckFailed, true),
                ("time", Forever, false, s_short, ContainedEnding.TimeUp, true),
                ("failed after the time", static async () => { await Swallowed(Forever).ConfigureAwait(false); Fail(); }, false, s_short, ContainedEnding.TimeUp, true),
                ("hidden", static () => Swallowed(Forever), false, s_short, ContainedEnding.TimeUp, true),
                ("no time", Forever, false, TimeSpan.Zero, ContainedEnding.TimeUp, false),
                ("gone", Forever, true, TimeSpan.FromMinutes(1), ContainedEnding.VisitorLeft, false),
            })
            {
                bool started = false;
                ContainedResult result = await Bounded(ContainedWork.Run(() =>
                {
                    started = true;
                    return work();
                }, limit, left ? gone.Token : CancellationToken.None), cancellationToken).ConfigureAwait(false);
                Check.Equal(ending, result.Ending, name);
                Check.Equal(ending == ContainedEnding.CheckFailed, result.Stop is not null, name + ": a stop with a message");
                Check.Equal(starts, started, name + ": started");
            }

            Check.Equal(1, (await File.ReadAllLinesAsync(file, cancellationToken).ConfigureAwait(false)).Length, "lines in the stop report");
        }
        finally
        {
            Environment.SetEnvironmentVariable(StopReport.Variable, before);
            File.Delete(file);
        }

        Check.Equal(CancellationToken.None, ContainedWork.Token, "the signal outside a request");
        Check.True(!WorkSignal.Current.IsOn, "the signal outside a request is off");
    }

    [Test]
    private static async Task A_calculation_ends_with_its_request(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.CompileHandlers("calculations", s_calculations, ["calculate"], cancellationToken).ConfigureAwait(false);
        object? stock = code.Call("make");
        foreach (string how in new[] { "loop", "calls", "silent", "function", "interface", "sequence", "yields", "lists", "visit" })
        {
            foreach (bool left in new[] { false, true })
            {
                (ContainedResult result, AskedCall call) = await Ask(code, left, [how, stock], cancellationToken).ConfigureAwait(false);
                Check.Equal(left ? ContainedEnding.VisitorLeft : ContainedEnding.TimeUp, result.Ending, how);
                Check.Equal(0, call.Given, how + ": answers");
                Check.Equal("10 [1, 2]", await Bounded(Task.Run(() => (string?)code.Call("shown", stock)), cancellationToken).ConfigureAwait(false), how);
            }
        }

        (ContainedResult fine, AskedCall answered) = await Ask(code, false, ["none", stock], cancellationToken, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
        Check.Equal(ContainedEnding.Finished, fine.Ending, "a request in time");
        Check.Equal(0L, (long)answered.Answer!, "its answer");
    }

    [Test]
    private static async Task A_wait_ends_with_its_request(CancellationToken cancellationToken)
    {
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        int port = ((IPEndPoint)silent.LocalEndpoint).Port;
        string address = "http://127.0.0.1:" + port + "/";
        using CompiledCode code = await CompiledCode.CompileHandlers("waits", s_waits, ["wait"], cancellationToken).ConfigureAwait(false);
        using CompiledCode noSignal = await CompiledCode.CompileHandlers("nosignal", s_noSignal, ["wait"], cancellationToken).ConfigureAwait(false);
        foreach ((CompiledCode from, string how) in new[] { (code, "delay"), (code, "together"), (code, "many"), (code, "fetch"), (noSignal, "download") })
        {
            foreach (bool left in new[] { false, true })
            {
                Task<TcpClient>? visitor = how is "fetch" or "download" ? silent.AcceptTcpClientAsync(cancellationToken).AsTask() : null;
                (ContainedResult result, AskedCall call) = await Ask(from, left, [how, address], cancellationToken, TimeSpan.FromMilliseconds(400)).ConfigureAwait(false);
                Check.Equal(left ? ContainedEnding.VisitorLeft : ContainedEnding.TimeUp, result.Ending, how);
                Check.Equal(0, call.Given, how + ": answers");
                if (visitor is not null)
                {
                    using TcpClient asked = await Bounded(visitor, cancellationToken).ConfigureAwait(false);
                    if (how == "fetch")
                    {
                        await Bounded(ReadToEnd(asked), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }

        using CompiledCode other = await CompiledCode.CompileHandlers("otherwait", s_otherWait, ["connect"], cancellationToken).ConfigureAwait(false);
        (ContainedResult connected, AskedCall answer) = await Ask(other, false, [(long)port], cancellationToken, TimeSpan.FromMinutes(1)).ConfigureAwait(false);
        Check.Equal(ContainedEnding.Finished, connected.Ending, "connect: " + connected.Stop?.Message);
        Check.Equal(true, (bool)answer.Answer!, "connected");
        await Late_faults_are_observed(cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task A_database_call_ends_with_its_request(CancellationToken cancellationToken)
    {
        PretendDatabase provider = SharedDatabase.Provider;
        AgniDatabase database = await SharedDatabase.Open().ConfigureAwait(false);
        var look = new DatabaseCommand("select id", "select id", "select", null, [], ["id:Int"]);
        Func<PretendDatabase.Execution, System.Data.Common.DbDataReader> quick = provider.Read;
        FieldInfo known = typeof(AgniDatabase).GetField("opened", BindingFlags.NonPublic | BindingFlags.Static)!;
        System.Data.Common.DbDataReader UntilCancel(PretendDatabase.Execution execution)
        {
            SpinWait.SpinUntil(() => provider.Events.Contains("cancel"), TimeSpan.FromSeconds(20));
            throw new PretendDatabase.Failure("stopped", 9);
        }
        try
        {
            foreach ((string name, bool inside, bool left, long own, ContainedEnding ending, string deaf) in new[]
            {
                ("alone", false, false, 30L, ContainedEnding.TimeUp, ""),
                ("alone", false, true, 30L, ContainedEnding.VisitorLeft, ""),
                ("transaction", true, false, 30L, ContainedEnding.TimeUp, ""),
                ("transaction", true, true, 30L, ContainedEnding.VisitorLeft, ""),
                ("own limit", false, false, 1L, ContainedEnding.Finished, ""),
                ("a database that does not answer", false, false, 30L, ContainedEnding.TimeUp, "read"),
                ("a database that does not answer a transaction", true, true, 30L, ContainedEnding.VisitorLeft, "read"),
                ("a cancel that waits for the database", false, false, 30L, ContainedEnding.TimeUp, "cancel"),
                ("a begin that waits for the database", true, false, 30L, ContainedEnding.TimeUp, "begin"),
                ("a rollback that waits for the database", true, false, 30L, ContainedEnding.TimeUp, "rollback"),
                ("a begin that comes after its own limit", true, false, 1L, ContainedEnding.Finished, "begin"),
                ("a first opening that waits for the database", false, false, 30L, ContainedEnding.TimeUp, "open"),
                ("forty cancels that wait for the database", true, false, 30L, ContainedEnding.TimeUp, "cancel"),
            })
            {
                provider.Events.Clear();
                var answering = new TaskCompletionSource();
                void Wait() => SpinWait.SpinUntil(() => answering.Task.IsCompleted, TimeSpan.FromSeconds(20));
                provider.ReadLater = deaf is "read" or "cancel" ? async (_, stop) =>
                {
                    using CancellationTokenRegistration waiting = deaf == "cancel" ? stop.Register(Wait) : default;
                    await answering.Task.ConfigureAwait(false);
                    throw new PretendDatabase.Failure("stopped", 9);
                } : null;
                provider.Starting = deaf == "begin" ? _ => Wait() : static _ => { };
                provider.Ending = deaf == "rollback" ? Wait : static () => { };
                provider.Connecting = deaf == "open" ? Wait : static () => { };
                provider.Read = deaf == "rollback" ? quick : UntilCancel;
                if (deaf == "open")
                {
                    known.SetValue(null, null);
                }

                string? answered = null;
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                async Task Work(bool begins)
                {
                    AgniDatabase used = deaf == "open" ? await SharedDatabase.Open().ConfigureAwait(false) : database.WithLimit(own);
                    if (begins)
                    {
                        DatabaseOpening begun = await used.Begin().ConfigureAwait(false);
                        if (begun.Failed)
                        {
                            answered = begun.FailureKind;
                            return;
                        }

                        used = begun.Database;
                    }

                    DatabaseAnswer read = await used.Read(look, new DatabaseValues(), 5).ConfigureAwait(false);
                    if (deaf == "rollback")
                    {
                        await ContainedWork.Until(Task.Delay(Timeout.Infinite, CancellationToken.None)).ConfigureAwait(false);
                    }

                    answered = read.FailureKind;
                }

                ContainedResult[] results = await Task.WhenAll(Enumerable.Range(0, name.StartsWith("forty", StringComparison.Ordinal) ? 40 : 1).Select(at =>
                    End(() => Work(inside && at % 2 == 0), left, own == 1 ? TimeSpan.FromMinutes(1) : s_short, cancellationToken))).ConfigureAwait(false);
                ContainedResult result = results[^1];
                TimeSpan took = System.Diagnostics.Stopwatch.GetElapsedTime(started);
                Check.True(took < TimeSpan.FromSeconds(5), name + ": the request ended after " + took);
                answering.SetResult();
                await Bounded(Task.Run(() => SpinWait.SpinUntil(() => provider.Events.Count(static e => e == "open") == provider.Events.Count(static e => e == "close"), TimeSpan.FromSeconds(20))), cancellationToken).ConfigureAwait(false);
                string events = string.Join(" ", provider.Events);
                Check.Equal(ending, result.Ending, name + ": " + events);
                Check.Equal(ending == ContainedEnding.Finished ? "TimeLimit" : null, answered, name + ": what the handler saw");
                Check.Equal(inside, events.Contains("rollback", StringComparison.Ordinal), name + ": " + events);
                Check.True(!events.Contains("commit", StringComparison.Ordinal), name + ": " + events);
                Check.Equal(provider.Events.Count(static e => e == "open"), provider.Events.Count(static e => e == "close"), name + ": " + events);
            }
        }
        finally
        {
            provider.Read = quick;
            provider.ReadLater = null;
            provider.Starting = static _ => { };
            provider.Ending = static () => { };
            provider.Connecting = static () => { };
            known.SetValue(null, database);
        }

        provider.Events.Clear();
        var sleeping = new TaskCompletionSource();
        Task<ContainedResult> held = ContainedWork.Run(async () =>
        {
            DatabaseOpening begun = await database.Begin().ConfigureAwait(false);
            await sleeping.Task.ConfigureAwait(false);
            GC.KeepAlive(begun);
        }, s_short, CancellationToken.None);
        await Bounded(Task.Run(() => SpinWait.SpinUntil(() => provider.Events.Contains("close"), TimeSpan.FromSeconds(20))), cancellationToken).ConfigureAwait(false);
        Check.Contains("rollback", string.Join(" ", provider.Events));
        sleeping.SetResult();
        Check.Equal(ContainedEnding.TimeUp, (await Bounded(held, cancellationToken).ConfigureAwait(false)).Ending, "the holder of a transaction");
    }

    [Test]
    private static async Task Only_code_that_a_handler_reaches_is_checked(CancellationToken cancellationToken)
    {
        using CompiledCode ordinary = await CompiledCode.CompileHandlers("ordinary", s_calculations, [], cancellationToken).ConfigureAwait(false);
        using CompiledCode web = await CompiledCode.CompileHandlers("webprogram", s_calculations, ["calculate"], cancellationToken).ConfigureAwait(false);
        Check.True(!Names(ordinary.ProgramPath).Overlaps(["WorkSignal", "ContainedWork"]), "an ordinary program knows nothing of requests");
        Check.True(Names(web.ProgramPath).Contains("WorkSignal"), "a web program does");
        foreach ((string function, bool longer) in new[] { ("spin", true), ("grow", true), ("$body$calculate", true), ("unreached", false), ("apply", false), ("make", false) })
        {
            Check.Equal(longer, web.CodeSize(function) > ordinary.CodeSize(function), function);
            Check.True(longer || web.CodeSize(function) == ordinary.CodeSize(function), function + " is unchanged");
        }
    }

    [Test]
    private static async Task Each_of_many_requests_has_its_own_end(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.CompileHandlers("crowd", s_waits, ["wait"], cancellationToken).ConfigureAwait(false);
        using var gone = new CancellationTokenSource();
        Task<(ContainedEnding Ending, object? Answer)>[] requests = [.. Enumerable.Range(0, 300).Select(at => Task.Run(async () =>
        {
            var call = new AskedCall([at % 3 == 0 ? "turns" : "delay", string.Empty]);
            ContainedResult result = await ContainedWork.Run(() => code.CallAsync("Answer", 0L, call),
                at % 3 == 2 ? TimeSpan.FromMilliseconds(at) : TimeSpan.FromMinutes(1), at % 3 == 1 ? gone.Token : CancellationToken.None).ConfigureAwait(false);
            return (result.Ending, call.Answer);
        }))];
        await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        await gone.CancelAsync().ConfigureAwait(false);
        (ContainedEnding Ending, object? Answer)[] results = await Bounded(Task.WhenAll(requests), cancellationToken).ConfigureAwait(false);
        for (int i = 0; i < results.Length; i++)
        {
            Check.Equal((i % 3) switch { 0 => ContainedEnding.Finished, 1 => ContainedEnding.VisitorLeft, _ => ContainedEnding.TimeUp }, results[i].Ending, "request " + i);
            Check.Equal(i % 3 == 0 ? "20" : null, (string?)results[i].Answer, "request " + i);
        }
    }

    private static async Task Late_faults_are_observed(CancellationToken cancellationToken)
    {
        static async Task Late(string name)
        {
            await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            throw new FormatException("late " + name);
        }

        static async Task<int> LateAnswer(string name)
        {
            await Late(name).ConfigureAwait(false);
            return 1;
        }

        static async Task Forgotten(string name, Func<Task> start)
        {
            await Task.WhenAll(start(), ContainedWork.Until(Task.Delay(Timeout.Infinite, CancellationToken.None))).ConfigureAwait(false);
            Check.Fail(name + " did not end");
        }

        static Task Left(Task child)
        {
            GC.KeepAlive(child);
            return Task.CompletedTask;
        }

        var unseen = new System.Collections.Concurrent.ConcurrentBag<string>();
        void Keep(object? sender, UnobservedTaskExceptionEventArgs late)
        {
            foreach (Exception error in late.Exception.InnerExceptions.Where(static error => error is FormatException))
            {
                unseen.Add(error.Message);
            }
        }

        TaskScheduler.UnobservedTaskException += Keep;
        try
        {
            foreach ((string name, Func<Task> start) in new (string, Func<Task>)[]
            {
                ("call", static () => ContainedWork.Until(Late("call"))),
                ("call with an answer", static () => ContainedWork.Until(LateAnswer("call with an answer"))),
                ("child", static () => Left(AgniParallel.StartAsync(() => Late("child")))),
                ("child with an answer", static () => Left(AgniParallel.StartAsync(() => LateAnswer("child with an answer")))),
            })
            {
                Check.Equal(ContainedEnding.TimeUp, (await End(() => Forgotten(name, start), false, TimeSpan.FromMilliseconds(20), cancellationToken).ConfigureAwait(false)).Ending, name);
            }

            await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < 3; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }

            Check.Equal("", string.Join(", ", unseen), "faults nobody observed");
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= Keep;
        }
    }

    private static async Task<(ContainedResult Result, AskedCall Call)> Ask(
        CompiledCode code, bool left, object?[] inputs, CancellationToken cancellationToken, TimeSpan? limit = null)
    {
        var call = new AskedCall(inputs);
        return (await End(() => code.CallAsync("Answer", 0L, call), left, limit ?? s_short, cancellationToken).ConfigureAwait(false), call);
    }

    private static async Task<ContainedResult> End(Func<Task> work, bool left, TimeSpan after, CancellationToken cancellationToken)
    {
        using var gone = new CancellationTokenSource(left ? after : Timeout.InfiniteTimeSpan);
        return await Bounded(ContainedWork.Run(work, left ? TimeSpan.FromMinutes(1) : after, gone.Token), cancellationToken).ConfigureAwait(false);
    }

    private static Task<T> Bounded<T>(Task<T> work, CancellationToken cancellationToken) => work.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken);

    private static async Task Swallowed(Func<Task> work)
    {
        try
        {
            await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static async Task<long> ReadToEnd(TcpClient client)
    {
        var buffer = new byte[4096];
        long all = 0;
        while (await client.GetStream().ReadAsync(buffer).ConfigureAwait(false) is > 0 and int read)
        {
            all += read;
        }

        return all;
    }

    private static HashSet<string> Names(string program)
    {
        using var file = new PEReader(File.OpenRead(program));
        MetadataReader reader = file.GetMetadataReader();
        return [.. reader.TypeReferences.Select(handle => reader.GetString(reader.GetTypeReference(handle).Name))];
    }

    private sealed class AskedCall(object?[] inputs) : WebCall
    {
        public object? Answer { get; private set; }

        public int Given { get; private set; }

        public override object? Input(int parameter) => inputs[parameter];

        public override void Give(object? answer)
        {
            Answer = answer;
            Given++;
        }
    }
}
