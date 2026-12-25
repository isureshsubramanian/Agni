using Agni.Runtime;
using Agni.TestRunner;
using Agni.Tests.DatabaseGroup;

namespace Agni.Web.Tests.Groundwork;

internal static class ContainedStopTests
{
    private const string Source = """
        foreign "System.Int64" {
            fn Parse(text: Text) -> Int
        }

        type Small = Int where value >= 0 and value < 10

        record Bag {
            names: List<Text>
        }

        keeper Stock {
            var on_hand: Int
            var log: List<Int>
            var prices: Map<Text, Int>
            var bag: Bag
            var grid: List<List<Int>>

            invariant on_hand >= 0
        }

        keeper Other {
            var n: Int
        }

        fn make() -> Stock {
            return Stock(on_hand: 10, log: [1, 2], prices: ["a": 1], bag: Bag(names: ["x"]), grid: [[1], [2]])
        }

        fn make_other() -> Other {
            return Other(n: 1)
        }

        fn shown(stock: Stock) -> Text {
            return with stock {
                "{stock.on_hand} {stock.log} {stock.prices} {stock.bag} {stock.grid}"
            }
        }

        fn other_shown(other: Other) -> Int {
            return with other {
                other.n
            }
        }

        fn fine(stock: Stock) -> Int {
            return with stock {
                stock.on_hand
            }
        }

        fn deeper(n: Int) -> Int {
            return deeper(n + 1) + 1
        }

        fn half(n: Int) -> Int
            requires n > 0
        {
            return n / 2
        }

        fn nothing() -> Int? {
            return None
        }

        fn stop(stock: Stock, how: Text, zero: Int) {
            let xs = [1, 2, 3]
            let r = match how {
                "zero" => 1 / zero
                "big" => 9223372036854775807 + zero + 1
                "index" => xs[zero + 3]
                "absent" => nothing().unwrap()
                "promise" => half(zero)
                "deep" => deeper(zero)
                _ => 0
            }
            if how == "assert" {
                assert zero == 1
            }
            if how == "range" {
                let s: Small = zero + 10
                print("{s}")
            }
            if how == "keeper" {
                with stock {
                    stock.on_hand = zero - 1
                }
            }
            print("{r}")
        }

        fn change(stock: Stock, other: Other, zero: Int) {
            with stock, other {
                stock.on_hand += 5
                mut stock.log.push(3)
                mut stock.log.push(4)
                mut stock.log.set(0, 99)
                mut stock.prices.set("b", 2)
                var names = stock.bag.names
                mut names.push("y")
                stock.bag = Bag(names: names)
                var row = stock.grid[0]
                mut row.push(7)
                mut stock.grid.set(0, row)
                other.n = 50
                other.n = 1 / zero
            }
        }

        async fn child(stock: Stock, other: Other, zero: Int) -> Int {
            change(stock, other, zero)
            return 1
        }

        async fn children(stock: Stock, other: Other, zero: Int) {
            let (a, b) = await parallel { child(stock, other, zero), child(stock, other, zero) }
            print("{a} {b}")
        }

        fn dot_net(stock: Stock, other: Other, zero: Int) {
            with stock, other {
                stock.on_hand = 77
                other.n = 77
                stock.on_hand = Parse("not a number") + zero
            }
        }

        fn main() {
            let stock = make()
            stop(stock, "zero", 0)
        }
        """;

    private const string Untouched = "10 [1, 2] [\"a\": 1] Bag(names: [\"x\"]) [[1], [2]]";

    [Test]
    private static async Task A_failed_check_ends_only_its_own_request(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.Compile("stops", Source, cancellationToken).ConfigureAwait(false);
        object? stock = code.Call("make");
        foreach ((string how, StopKind kind) in new[]
        {
            ("zero", StopKind.DivisionByZero),
            ("big", StopKind.Overflow),
            ("index", StopKind.IndexOutOfRange),
            ("absent", StopKind.AbsentValue),
            ("promise", StopKind.RequiresBroken),
            ("deep", StopKind.CallsTooDeep),
            ("assert", StopKind.AssertFailed),
            ("range", StopKind.RangeRuleBroken),
            ("keeper", StopKind.InvariantBroken),
        })
        {
            Task<ContainedStop?>[] requests = [.. Enumerable.Range(0, 50).Select(at => Task.Run(() => ContainedWork.Run(async () =>
            {
                await Task.Yield();
                code.Call(at == 25 ? "stop" : "fine", at == 25 ? [stock, how, 0L] : [stock]);
            }), cancellationToken))];
            ContainedStop?[] answers = await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
            Check.Equal(kind, answers[25]?.Kind, how);
            Check.Contains("stops.agni:", answers[25]!.Message);
            Check.Equal(49, answers.Count(static answer => answer is null), how + ": requests that finished");
            Check.Equal(Untouched, (string?)code.Call("shown", stock), how);
        }
    }

    [Test]
    private static async Task A_stop_inside_a_visit_puts_the_keepers_back(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.Compile("visits", Source, cancellationToken).ConfigureAwait(false);
        foreach ((string function, StopKind kind) in new[]
        {
            ("change", StopKind.DivisionByZero),
            ("children", StopKind.DivisionByZero),
            ("dot_net", StopKind.ForeignFailed),
        })
        {
            object? stock = code.Call("make");
            object? other = code.Call("make_other");
            ContainedStop? stop = await Bounded(ContainedWork.Run(() => code.CallAsync(function, stock, other, 0L)), cancellationToken).ConfigureAwait(false);
            Check.Equal(kind, stop?.Kind, function);
            Check.Equal(Untouched, await Bounded(Task.Run(() => (string?)code.Call("shown", stock)), cancellationToken).ConfigureAwait(false), function);
            Check.Equal(1L, await Bounded(Task.Run(() => (long)code.Call("other_shown", other)!), cancellationToken).ConfigureAwait(false), function);

            stop = await Bounded(ContainedWork.Run(() => code.CallAsync("change", stock, other, 2L)), cancellationToken).ConfigureAwait(false);
            Check.True(stop is null, function + ": the next visit works. " + stop?.Message);
            Check.Equal("15 [99, 2, 3, 4] [\"a\": 1, \"b\": 2] Bag(names: [\"x\", \"y\"]) [[1, 7], [2]]", (string?)code.Call("shown", stock), function);
        }
    }

    [Test]
    private static async Task A_stop_cannot_be_hidden_and_other_errors_pass_through(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.Compile("hidden", Source, cancellationToken).ConfigureAwait(false);
        object? stock = code.Call("make");
        bool reached = false;
        ContainedStop? stop = await ContainedWork.Run(() =>
        {
            Swallow(() => code.Call("stop", stock, "zero", 0L));
            code.Call("fine", stock);
            reached = true;
            return Task.CompletedTask;
        }).ConfigureAwait(false);
        Check.Equal(StopKind.DivisionByZero, stop?.Kind, "the first stop is the answer");
        Check.True(!reached, "a visit after a hidden stop does not run");

        string passed = string.Empty;
        try
        {
            await ContainedWork.Run(static () => throw new FormatException("other")).ConfigureAwait(false);
        }
        catch (FormatException error)
        {
            passed = error.Message;
        }

        Check.Equal("other", passed, "an error that is not a stop");
    }

    [Test]
    private static async Task A_stop_undoes_the_open_transaction(CancellationToken cancellationToken)
    {
        PretendDatabase provider = new();
        DatabaseDriver.Use("postgresql", provider);
        string? before = Environment.GetEnvironmentVariable("DATABASE_URL");
        Environment.SetEnvironmentVariable("DATABASE_URL", "postgresql://u:p@localhost/db");
        try
        {
            DatabaseOpening opening = await AgniDatabase.Open("postgresql", "{\"kind\":\"postgresql\",\"changeRecord\":true,\"commands\":[]}").ConfigureAwait(false);
            Check.True(!opening.Failed, opening.FailureMessage);
            foreach (bool hidden in new[] { false, true })
            {
                provider.Events.Clear();
                ContainedStop? stop = await Bounded(ContainedWork.Run(async () =>
                {
                    DatabaseOpening begun = await opening.Database.Begin().ConfigureAwait(false);
                    void Fail() => ProgramStop.Stop(StopKind.AssertFailed, new SourceLocation("a.agni", 1, 1), string.Empty);
                    if (hidden)
                    {
                        Swallow(Fail);
                    }
                    else
                    {
                        Fail();
                    }

                    await begun.Database.Save().ConfigureAwait(false);
                }), cancellationToken).ConfigureAwait(false);
                Check.Equal(StopKind.AssertFailed, stop?.Kind, "the stop");
                string events = string.Join(" ", provider.Events);
                Check.Contains("rollback", events);
                Check.True(!events.Contains("commit", StringComparison.Ordinal), events);
                Check.Contains("close", events);
            }

            provider.Events.Clear();
            var undone = new TaskCompletionSource();
            Task<ContainedStop?> slow = ContainedWork.Run(async () =>
            {
                Task<long> failing = AgniParallel.StartAsync<long>(async () =>
                {
                    await opening.Database.Begin().ConfigureAwait(false);
                    ProgramStop.Stop(StopKind.AssertFailed, new SourceLocation("a.agni", 1, 1), string.Empty);
                    return 1;
                });
                Task waiting = AgniParallel.StartAsync(() => undone.Task);
                await Task.WhenAll(failing, waiting).ConfigureAwait(false);
            });
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            while (!provider.Events.Contains("rollback") && !limit.IsCancellationRequested)
            {
                await Task.Delay(5, cancellationToken).ConfigureAwait(false);
            }

            Check.True(!limit.IsCancellationRequested, "the transaction is undone while another part of the request still works");
            undone.SetResult();
            Check.Equal(StopKind.AssertFailed, (await Bounded(slow, cancellationToken).ConfigureAwait(false))?.Kind, "the stop");
        }
        finally
        {
            Environment.SetEnvironmentVariable("DATABASE_URL", before);
        }
    }

    [Test]
    private static async Task Every_stop_of_many_requests_is_reported(CancellationToken cancellationToken)
    {
        string file = Path.GetTempFileName();
        string? before = Environment.GetEnvironmentVariable(StopReport.Variable);
        Environment.SetEnvironmentVariable(StopReport.Variable, file);
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 200).Select(static at => Task.Run(() => ContainedWork.Run(() =>
            {
                ProgramStop.Stop(StopKind.AssertFailed, new SourceLocation("a.agni", at, 1), string.Empty);
                return Task.CompletedTask;
            })))).ConfigureAwait(false);
            string[] lines = await File.ReadAllLinesAsync(file, cancellationToken).ConfigureAwait(false);
            Check.Equal(200, lines.Distinct(StringComparer.Ordinal).Count(static line => line.EndsWith('}')), "lines in the stop report");
        }
        finally
        {
            Environment.SetEnvironmentVariable(StopReport.Variable, before);
            File.Delete(file);
        }
    }

    [Test]
    private static async Task Without_a_server_a_failed_check_still_ends_the_program(CancellationToken cancellationToken)
    {
        using CompiledCode code = await CompiledCode.Compile("alone", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), [code.ProgramPath], Path.GetDirectoryName(code.ProgramPath)!, environment: null, cancellationToken)
            .ConfigureAwait(false);
        Check.Equal(ProgramStop.ExitCode, run.ExitCode, run.Error);
        Check.Contains("Agni stopped the program: division by zero", run.Error);
        Check.Equal(string.Empty, run.Output, "what the program printed");
    }

    private static Task<T> Bounded<T>(Task<T> work, CancellationToken cancellationToken) => work.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

    private static void Swallow(Action work)
    {
        try
        {
            work();
        }
        catch (Exception error) when (error is not CheckFailedException)
        {
        }
    }
}
