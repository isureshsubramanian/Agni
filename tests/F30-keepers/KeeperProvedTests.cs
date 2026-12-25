using System.Text.Json;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Bounded;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Replayed;
using Agni.Tests.Tested;
using Agni.Tests.Tooling;

namespace Agni.Tests.Keepers;

internal static class KeeperProvedTests
{
    private const string Counter =
        "keeper Counter {\n    var n: Int\n\n    invariant n >= 0\n    invariant n <= 1000\n}\n\n"
        + "fn bump(counter: Counter) {\n    with counter {\n        if counter.n < 1000 {\n            counter.n += 1\n        }\n    }\n}\n\n"
        + "fn main() {\n    let counter = Counter(n: 0)\n    bump(counter)\n}\n";

    private const string Stock =
        "keeper Stock {\n    var on_hand: Int\n    var reserved: Int\n\n    invariant reserved >= 0\n    invariant reserved <= on_hand\n}\n\n"
        + "fn reserve(stock: Stock, count: Int) -> Bool\n    requires count >= 0\n{\n    with stock {\n        if count > stock.on_hand - stock.reserved {\n            return false\n        }\n\n"
        + "        stock.reserved += count\n    }\n\n    return true\n}\n\n"
        + "fn main() {\n    let stock = Stock(on_hand: 5, reserved: 0)\n    let done = reserve(stock, 2)\n    print(\"{done}\")\n}\n";

    private const string ShelfKeeper =
        "keeper Shelf {\n    var on_hand: Int\n\n    invariant on_hand >= 0\n\n"
        + "    mut fn take(count: Int)\n        requires count >= 0\n        requires count <= on_hand\n        ensures on_hand == old(on_hand) - count\n    {\n        on_hand -= count\n    }\n}\n\n";

    private const string Spills = ShelfKeeper
        + "fn spill(shelf: Shelf, count: Int)\n    requires count >= 0\n    requires count <= 100\n{\n    with shelf {\n        shelf.on_hand -= count\n    }\n}\n\n"
        + "fn shelf_of(count: Int) -> Shelf {\n    return Shelf(on_hand: count)\n}\n\n"
        + "fn main() {\n}\n";

    private const string HeldKeeper =
        "keeper Counter {\n    var n: Int\n}\n\nrecord Site {\n    name: Text\n    counter: Counter\n}\n\n"
        + "fn tick(site: Site, by: Int) {\n    let counter = site.counter\n    with counter {\n        counter.n = 1 + by\n    }\n}\n\n"
        + "fn main() {\n}\n";

    private const string Gauge = "keeper Gauge {\n    var n: Int\n\n    invariant n >= 0\n}\n\n";

    private const string Honest = Gauge
        + "keeper Pair {\n    var x: Int\n\n    invariant x <= 5\n}\n\n"
        + "fn both(a: Pair, b: Pair) {\n    with a, b {\n        a.x = 0\n        b.x = 9\n        let v = a.x\n        b.x = v\n    }\n}\n\n"
        + "fn twice(g: Gauge) {\n    with g {\n        g.n = 5\n    }\n\n    with g {\n        g.n -= 5\n    }\n}\n\n"
        + "fn climb(g: Gauge) {\n    with g {\n        g.n = 0\n        for step in [1, 2, 3] {\n            g.n += step\n        }\n    }\n}\n\n"
        + "fn level(g: Gauge) -> Int {\n    return with g {\n        g.n\n    }\n}\n\n"
        + "fn reread(g: Gauge) {\n    with g {\n        g.n = 3\n    }\n\n    assert level(g) == 3\n}\n\n"
        + "fn main() {\n}\n";

    private const string Generated = Gauge
        + "keeper Box {\n    var low: Int\n    var high: Int\n\n    invariant low >= 0\n    invariant low <= high\n\n"
        + "    fn width() -> Int\n        ensures result >= 0\n    {\n        return high - low\n    }\n\n"
        + "    mut fn shrink(by: Int)\n        requires by >= 0\n        requires by <= high - low\n        ensures high == old(high) - by + 1\n    {\n        high -= by\n    }\n}\n\n"
        + "fn level(g: Gauge) -> Int\n    ensures result >= 0\n{\n    return with g {\n        g.n\n    }\n}\n\n"
        + "fn main() {\n}\n";

    [Test]
    private static async Task Samples_proved(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("S1: sell keeps the invariants of both keepers on every exit", async token =>
        {
            VerificationReport report = ProvedKit.Verify(await KeeperSamplesTests.SampleAsync("s1-sell.agni", token).ConfigureAwait(false), token);
            Check.Equal(4, Of(report, "sell").Count, "two exits, one check for each keeper at each");
            IsProved(report, "sell", "a visit to stock keeps invariant on_hand >= 0");
            IsProved(report, "sell", "a visit to ledger keeps invariant sold >= 0");
            Check.True(Of(report, "sell").All(static v => v.Proved), "every exit of sell keeps both invariants");
            IsProved(report, "main", "a new stock keeps invariant on_hand >= 0");
            IsProved(report, "main", "a new ledger keeps invariant sold >= 0");
            IReadOnlyList<OverflowVerdict> overflows = ProvedKit.Overflows(report, "sell");
            Check.Equal(2, overflows.Count, "the '-' on stock and the '+' on ledger");
            Check.Equal(1, overflows.Count(static o => o.Proved), "the '-' is Proved; the '+' on ledger.sold is not, since sold may already be near the largest Int");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("S3: a guarded push keeps a kept list within its limit", async token =>
        {
            VerificationReport report = ProvedKit.Verify(await KeeperSamplesTests.SampleAsync("s3-list-limit.agni", token).ConfigureAwait(false), token);
            Check.Equal(2, Of(report, "add").Count, "the early return and the end of the visit");
            Check.True(Of(report, "add").All(static v => v.Proved), "every exit of add keeps items.length <= 100: " + string.Join("; ", Of(report, "add").Select(static v => v.Reason)));
            IsProved(report, "main", "a new basket keeps invariant items.length <= 100");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("S4: a keeper function's promises carry the proof of sell", async token =>
        {
            VerificationReport report = ProvedKit.Verify(await KeeperSamplesTests.SampleAsync("s4-keeper-function.agni", token).ConfigureAwait(false), token);
            ProvedKit.IsProved(report, "Stock.take", "requires n >= 0");
            ProvedKit.IsProved(report, "Stock.take", "requires n <= on_hand");
            ProvedKit.IsProved(report, "Stock.take", "ensures on_hand == old(on_hand) - n");
            Check.Equal(2, Of(report, "sell").Count, "the early return and the end of the visit");
            Check.True(Of(report, "sell").All(static v => v.Proved), "every exit of sell keeps on_hand >= 0");
            ProvedKit.AllOverflowsProved(report, "Stock.take");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("S5: each early return from inside the visit is checked", async token =>
        {
            VerificationReport report = ProvedKit.Verify(await KeeperSamplesTests.SampleAsync("s5-early-return.agni", token).ConfigureAwait(false), token);
            Check.Equal(6, Of(report, "deposit").Count, "three exits, two invariant lines each");
            foreach (KeeperVerdict verdict in Of(report, "deposit"))
            {
                Check.True(verdict.Proved, verdict.Shown + " is Proved, but: " + verdict.Reason);
            }

            IsProved(report, "main", "a new account keeps invariant balance <= limit");
            ProvedKit.AllOverflowsProved(report, "deposit");
            ProvedKit.EveryProofPassesTheKernel(report);
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Samples_broken_with_inputs(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("S2: a visit with no guard is Broken with the keeper's field shown", async token =>
        {
            VerificationReport report = await BrokenAsync("s2-unguarded.agni", token).ConfigureAwait(false);
            KeeperVerdict remove = Only(report, "remove");
            Check.True(remove.IsBroken && !remove.Proved, "remove is Broken: " + remove.Reason);
            Check.Equal("stock.on_hand = 0, n = 1", remove.Counterexample!.Shown, "the inputs, with the keeper field at the start of the visit");
            Check.Equal("Agni stopped the program: a visit to stock broke its promise invariant on_hand >= 0 at s2-unguarded.agni:11:5", remove.Counterexample.Stop, "the stop");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("S7: making a keeper with a value that breaks the invariant is Broken", async token =>
        {
            VerificationReport report = await BrokenAsync("s7-bad-start.agni", token).ConfigureAwait(false);
            KeeperVerdict made = Of(report, "main").Single(static v => v.AtMaking);
            Check.True(made.IsBroken && !made.Proved, "the new stock is Broken: " + made.Reason);
            Check.Equal("it fails when main() is run", made.Reason, "the reason");
            Check.Equal("Agni stopped the program: a new stock broke its promise invariant on_hand >= 0 at s7-bad-start.agni:7:17", made.Counterexample!.Stop, "the stop");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a record that holds a keeper can be made to run the case", async token =>
        {
            VerificationReport report = await CounterexampleKit.VerifyAsync(HeldKeeper, token).ConfigureAwait(false);
            OverflowVerdict tick = ProvedKit.Overflows(report, "tick").Single();
            Check.True(tick.IsBroken, "a tick of the largest count is Broken: " + tick.Reason);
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Honest_set_stays_not_sure(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("two names may be one keeper: a change through one forgets the other", async token =>
        {
            VerificationReport report = await CounterexampleKit.VerifyAsync(Honest, token).ConfigureAwait(false);
            KeeperVerdict[] both = [.. Of(report, "both")];
            Check.Equal(2, both.Length, "one check for each keeper");
            Check.True(both.All(static v => !v.Proved && !v.IsBroken), "neither is Proved nor Broken: " + string.Join("; ", both.Select(static v => v.Reason)));
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a second visit knows only the invariant, and a loop inside a visit is not followed", async token =>
        {
            VerificationReport report = await CounterexampleKit.VerifyAsync(Honest, token).ConfigureAwait(false);
            KeeperVerdict[] twice = [.. Of(report, "twice")];
            Check.True(twice[0].Proved, "the first visit sets 5: " + twice[0].Reason);
            Check.True(!twice[1].Proved && !twice[1].IsBroken, "the second visit may start from any n >= 0: " + twice[1].Reason);
            KeeperVerdict climb = Only(report, "climb");
            Check.True(!climb.Proved && !climb.IsBroken, "climb is not sure");
            Check.Contains(Limits.KeeperLoop, climb.Reason);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a field value read by another function is an unknown", async token =>
        {
            VerificationReport report = await CounterexampleKit.VerifyAsync(Honest, token).ConfigureAwait(false);
            AssertVerdict assert = BoundedKit.AssertOf(report, "reread", "level(g) == 3");
            Check.True(!assert.Proved && !assert.IsBroken, "the assert is not sure: " + assert.Reason);
            Check.True(Only(report, "reread").Proved, "the visit itself keeps n >= 0");
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Proved_check_dropped(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("proved checks are marked for the code generator to leave out", async token =>
        {
            CoreProgram program = CoreKit.Lower(Counter, "keepers.agni");
            VerificationReport report = Verifier.Verify(program, token);
            CoreProgram marked = KeeperVerdicts.MarkProved(program, report);
            Check.Equal(
                "fn bump(counter: Counter) -> Nothing\n  local temporary $t1: Int\n  do (KeeperEnter counter)\n  if (Less (KeeperGet counter 0) 1000)\n"
                + "    set $t1 = (AddInt (KeeperGet counter 0) 1)\n    do (KeeperSet counter 0 $t1)\n"
                + "  check proved keepervisitend (GreaterEqual (KeeperGet counter 0) 0)\n  check proved keepervisitend (LessEqual (KeeperGet counter 0) 1000)\n"
                + "  do (KeeperLeave counter)\n  return\n",
                CoreKit.Printed(marked, "bump"),
                "bump with its proved checks");
            Check.Contains("check proved keepermade (GreaterEqual 0 0)", CoreKit.Printed(marked, "main"));
            Check.True(CoreKit.Printed(program, "bump").Contains("check keepervisitend", StringComparison.Ordinal), "the original program is unchanged");
            CoreProgram built = KeeperVerdicts.MarkProved(program, Verifier.VerifyForBuild(program, token));
            Check.Equal(CoreKit.Printed(marked, "bump"), CoreKit.Printed(built, "bump"), "the build's quicker proof marks the same checks");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("broken checks and checks proved under an unchecked requires stay, and still stop", async token =>
        {
            CoreProgram program = CoreKit.Lower(Spills + Stock.Replace("fn main() {\n    let stock = Stock(on_hand: 5, reserved: 0)\n    let done = reserve(stock, 2)\n    print(\"{done}\")\n}\n", string.Empty, StringComparison.Ordinal), "keepers.agni");
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, token).ConfigureAwait(false);
            Check.True(Of(report, "reserve").All(static v => v.Proved), "reserve's checks are Proved");
            CoreProgram marked = KeeperVerdicts.MarkProved(program, report);
            Check.True(!CoreKit.Printed(marked, "spill").Contains("check proved", StringComparison.Ordinal), "the broken check stays");
            Check.True(!CoreKit.Printed(marked, "reserve").Contains("check proved", StringComparison.Ordinal), "reserve's requires has no checked caller, so its checks stay");
            CoreRunResult run = await CoreInterpreter.CallAsync(marked, "spill", [new CoreKeeperValue("Shelf", [0L]), 1L], TextWriter.Null, null, token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, run.Outcome, "spill still stops");
            Check.Equal(70, run.ExitCode, "exit code");
            Check.Equal("Agni stopped the program: a visit to shelf broke its promise invariant on_hand >= 0 at keepers.agni:21:5", run.StopMessage?.TrimEnd('\n'), "stop message");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a check proved from a helper's promise that is not proved stays, and still stops", async token =>
        {
            foreach ((string helper, string rule) in (ValueTuple<string, string>[])
            [
                ("fn small(n: Int) -> Bool\n    ensures result and n <= 1000\n{\n    return true\n}\n\n", "small(held)"),
                ("fn size(n: Int) -> Int\n    ensures result == 1 and n <= 1000\n{\n    return 1\n}\n\n", "held > -5 and size(held) == 1"),
                ("type Few = Int where value >= 1 and value <= 100\n\nfn few(n: Int) -> Few {\n    return n\n}\n\n", "few(held) >= 1"),
            ])
            {
                CoreProgram program = CoreKit.Lower(helper + "keeper Bag {\n    var held: Int\n\n    invariant " + rule + "\n}\n\n"
                    + "fn grow(b: Bag, n: Int) {\n    with b {\n        if n > 0 {\n            b.held = n\n        }\n    }\n}\n\nfn main() {\n    let b = Bag(held: 1)\n    grow(b, 5000)\n}\n", "keepers.agni");
                VerificationReport report = Verifier.Verify(program, token);
                KeeperVerdict visit = report.Keepers.Single(static k => k.Function == "grow");
                Check.True(!visit.Proved, "a visit is not Proved from a promise that is not proved, for invariant " + rule);
                Check.Contains("it uses what " + rule.Split('(')[0].Split(' ')[^1] + " promises, which is not proved", visit.Reason);
                CoreProgram marked = KeeperVerdicts.MarkProved(program, report);
                Check.True(!CoreKit.Printed(marked, "grow").Contains("check proved", StringComparison.Ordinal), "the check stays for invariant " + rule);
                CoreProgram built = KeeperVerdicts.MarkProved(program, Verifier.VerifyForBuild(program, token));
                Check.True(!CoreKit.Printed(built, "grow").Contains("check proved", StringComparison.Ordinal), "the build keeps the check for invariant " + rule);
                await Task.Yield();
            }

            CoreProgram honest = CoreKit.Lower("fn small(n: Int) -> Bool\n    ensures result == (n <= 1000)\n{\n    return n <= 1000\n}\n\nkeeper Bag {\n    var held: Int\n\n    invariant small(held)\n}\n\n"
                + "fn grow(b: Bag, n: Int) {\n    with b {\n        if n <= 1000 {\n            b.held = n\n        }\n    }\n}\n\nfn main() {\n    let b = Bag(held: 1)\n    grow(b, 500)\n}\n", "keepers.agni");
            Check.True(Verifier.Verify(honest, token).Keepers.All(static k => k.Proved), "a visit stays Proved when the helper's promise is Proved");
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Generated_tests_build_valid_keepers(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("generated keepers keep their invariant", async token =>
        {
            GeneratedReport report = await GeneratedKit.RunAsync(Generated, token).ConfigureAwait(false);
            GeneratedKit.Survives(report, "level");
            GeneratedKit.Survives(report, "Box.width");
            Check.True(GeneratedKit.Only(report, "level").InputsSkipped > 0, "keepers that break the invariant are left out");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a keeper function's wrong promise is caught and saved as a visit", async token =>
        {
            GeneratedReport report = await GeneratedKit.RunAsync(Generated, token).ConfigureAwait(false);
            GeneratedFunctionReport shrink = GeneratedKit.Caught(report, "Box.shrink", "ensures high == old(high) - by + 1");
            Check.Equal(1, shrink.Setup.Count, "one setup line");
            Check.True(shrink.Setup[0].StartsWith("let box = Box(low: ", StringComparison.Ordinal), "the keeper is made first: " + shrink.Setup[0]);
            Check.True(shrink.Call.StartsWith("with box { mut box.shrink(", StringComparison.Ordinal), "the call is inside a visit: " + shrink.Call);
            CoreRunResult saved = await GeneratedKit.RunSavedAsync(Generated, shrink, token).ConfigureAwait(false);
            Check.Equal(CoreRunOutcome.Stopped, saved.Outcome, "the saved test stops");
            Check.Contains("ensures high == old(high) - by + 1", saved.StopMessage ?? string.Empty);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("bounded follows a loop inside a visit", async token =>
        {
            VerificationReport plain = await BoundedKit.PlainAsync(Honest, token).ConfigureAwait(false);
            Check.True(!Only(plain, "climb").Proved, "climb is not sure without a bound");
            VerificationReport bounded = await BoundedKit.VerifyAsync(Honest, 4, token).ConfigureAwait(false);
            KeeperVerdict climb = Only(bounded, "climb");
            Check.True(climb.Proved && climb.Bound is null, "the loop ends within the bound, so climb is Proved: " + climb.Reason);
            Check.True(Of(bounded, "both").All(static v => !v.Proved), "both stays not sure with a bound");
        }, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Verify_json_lists_keeper_invariants(CancellationToken cancellationToken)
    {
        await TestRows.RunAsync("proved keeper checks with line and column", async token =>
        {
            using CliKit kit = CliKit.Open("f30-verify-json");
            await kit.WriteAsync("counter.agni", Counter, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "counter.agni", "--json").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement root = document.RootElement;
            Check.Equal("0 of 0 promises proved; 1 of 1 arithmetic check proved; 4 of 4 keeper invariant checks proved.", root.GetProperty("summary").GetString(), "summary");
            Check.True(root.GetProperty("allProved").GetBoolean(), "all proved");
            JsonElement[] keepers = [.. root.GetProperty("keepers").EnumerateArray()];
            Check.Equal(4, keepers.Length, "four keeper checks");
            Check.Equal("bump", keepers[0].GetProperty("function").GetString(), "function");
            Check.Equal("visit", keepers[0].GetProperty("kind").GetString(), "kind");
            Check.Equal("counter", keepers[0].GetProperty("keeper").GetString(), "keeper");
            Check.Equal("invariant n >= 0", keepers[0].GetProperty("text").GetString(), "text");
            Check.Equal(13, keepers[0].GetProperty("line").GetInt32(), "line of the end of the visit");
            Check.Equal(5, keepers[0].GetProperty("column").GetInt32(), "column of the end of the visit");
            Check.Equal("Proved", keepers[0].GetProperty("verdict").GetString(), "verdict");
            Check.Equal("made", keepers[2].GetProperty("kind").GetString(), "kind of the check when made");
            Check.Equal(17, keepers[2].GetProperty("line").GetInt32(), "line where the keeper is made");
            Check.Equal(19, keepers[2].GetProperty("column").GetInt32(), "column where the keeper is made");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a broken keeper check lists its inputs and fails the run", async token =>
        {
            using CliKit kit = CliKit.Open("f30-verify-json-broken");
            await kit.WriteAsync("spills.agni", Spills, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "spills.agni", "--json").ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, "exit code. " + result.Error);
            using JsonDocument document = JsonDocument.Parse(result.Output);
            JsonElement spill = document.RootElement.GetProperty("keepers").EnumerateArray()
                .Single(static k => k.GetProperty("function").GetString() == "spill");
            Check.Equal("Broken", spill.GetProperty("verdict").GetString(), "verdict");
            JsonElement[] inputs = [.. spill.GetProperty("counterexample").GetProperty("inputs").EnumerateArray()];
            Check.Equal("shelf.on_hand", inputs[0].GetProperty("name").GetString(), "the keeper field is an input");
            Check.Equal("0", inputs[0].GetProperty("value").GetString(), "its value");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("the text report shows keeper lines with the same words", async token =>
        {
            using CliKit kit = CliKit.Open("f30-verify-text");
            await kit.WriteAsync("honest.agni", Honest, token).ConfigureAwait(false);
            ProcessResult result = await kit.AgniAsync(token, "verify", "honest.agni").ConfigureAwait(false);
            Check.Equal(0, result.ExitCode, "exit code. " + result.Error);
            Check.Contains("Proved    twice  a visit to g keeps invariant n >= 0 at line 25, column 5", result.Output);
            Check.Contains("not sure  twice  a visit to g keeps invariant n >= 0 at line 29, column 5", result.Output);
            Check.Contains("keeper invariant checks proved", result.Output);
        }, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<VerificationReport> BrokenAsync(string fileName, CancellationToken cancellationToken)
    {
        string source = await KeeperSamplesTests.SampleAsync(fileName, cancellationToken).ConfigureAwait(false);
        return await Counterexamples.VerifyAsync(CoreKit.Lower(source, fileName), runMain: true, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<KeeperVerdict> Of(VerificationReport report, string function) =>
        [.. report.Keepers.Where(k => string.Equals(k.Function, function, StringComparison.Ordinal))];

    private static KeeperVerdict Only(VerificationReport report, string function)
    {
        IReadOnlyList<KeeperVerdict> found = Of(report, function);
        Check.Equal(1, found.Count, "keeper checks in " + function);
        return found[0];
    }

    private static void IsProved(VerificationReport report, string function, string shown)
    {
        KeeperVerdict? verdict = report.Keepers.FirstOrDefault(k => string.Equals(k.Function, function, StringComparison.Ordinal)
            && string.Equals(k.Shown, shown, StringComparison.Ordinal));
        Check.True(verdict is not null, $"no keeper check '{shown}' in {function}; found: " + string.Join("; ", report.Keepers.Select(static k => k.Function + ": " + k.Shown)));
        Check.True(verdict!.Proved, $"'{shown}' in {function} is Proved, but: {verdict.Reason}");
    }
}
