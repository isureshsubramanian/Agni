using System.Text.Json;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foundation;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Keepers;

internal static class KeeperCheckTests
{
    private const string Stock =
        "keeper Stock {\n    var on_hand: Int\n    var reserved: Int\n\n    invariant on_hand >= 0\n    invariant reserved <= on_hand\n\n"
        + "    fn available() -> Int {\n        return on_hand - reserved\n    }\n\n    mut fn take(count: Int) {\n        on_hand -= count\n    }\n}\n\n";

    private const string Make = "    let stock = Stock(on_hand: 10, reserved: 0)\n";

    private const string Holder = "record Holder {\n    stock: Stock\n}\n\n";

    private const string Count = "fn level(stock: Stock) -> Int {\n    return with stock {\n        stock.on_hand\n    }\n}\n\n";

    private static readonly DiagnosticCodeInfo[] None = [];

    [Test(Smoke = true)]
    private static async Task Access_outside_with_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Rows(
            [
                ("fields and functions inside with", Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n        stock.reserved = 1\n        stock.on_hand += 2\n        print(\"{stock.available()} {stock.on_hand}\")\n    }\n}\n", None, null),
                ("a field read outside with", Stock + "fn main() {\n" + Make + "    print(\"{stock.on_hand}\")\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "with stock { … }"),
                ("a function call outside with", Stock + "fn main() {\n" + Make + "    let n = stock.available()\n    print(\"{n}\")\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "with stock"),
                ("a mut function call outside with", Stock + "fn main() {\n" + Make + "    mut stock.take(1)\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], null),
                ("a field change outside with", Stock + "fn main() {\n" + Make + "    stock.on_hand = 4\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], null),
                ("a with on another keeper", Stock + "fn main() {\n" + Make + "    let other = Stock(on_hand: 1, reserved: 0)\n    with other {\n        print(\"{stock.on_hand}\")\n    }\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], null),
                ("a keeper reached through a record field", Stock + Holder + "fn main() {\n" + Make + "    let holder = Holder(stock: stock)\n    print(\"{holder.stock.on_hand}\")\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "let stock = holder.stock"),
                ("an inline function inside with", Stock + "fn main() {\n" + Make + "    with stock {\n        let read = fn() -> Int { stock.on_hand }\n        print(\"{read()}\")\n    }\n}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "inline function"),
                ("taken apart with match", Stock + "fn peek(stock: Stock) -> Int {\n    return match stock {\n        Stock(on_hand, reserved) => on_hand - reserved\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "taken apart"),
                ("a mut function called without mut", Stock + "fn main() {\n" + Make + "    with stock {\n        stock.take(1)\n    }\n}\n", [DiagnosticCodes.MutMissingAtCall], null),
                ("a plain function cannot change a field", "keeper Tally {\n    var n: Int\n\n    fn bump() {\n        n += 1\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.CannotChange], null),
                ("made with every field by name", Stock + "fn main() {\n    let stock = Stock(on_hand: 10)\n    with stock {\n        print(\"{stock.on_hand}\")\n    }\n}\n", [DiagnosticCodes.FieldsNotGiven], null),
                ("compared with ==", Stock + "fn main() {\n" + Make + "    let other = Stock(on_hand: 1, reserved: 0)\n    print(\"{stock == other}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "cannot compare keepers"),
                ("inserted into a text", Stock + "fn main() {\n" + Make + "    print(\"{stock}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "cannot be inserted"),
                ("a record holding a keeper is not printed", Stock + Holder + "fn main() {\n" + Make + "    print(\"{Holder(stock: stock)}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "holds a keeper"),
                ("a list of keepers has no contains", Stock + "fn main() {\n" + Make + "    let all = [stock]\n    print(\"{all.contains(stock)}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], null),
                ("replaced as a whole", Stock + "fn main() {\n    var stock = Stock(on_hand: 10, reserved: 0)\n    stock = Stock(on_hand: 1, reserved: 0)\n}\n", [DiagnosticCodes.KeeperAssignedWhole], null),
                ("forwarded generic replacement of a keeper", Stock + """
                    fn replace<T>(mut a: T, b: T) { a = b }
                    fn forward<U>(mut a: U, b: U) { replace(mut a, b) }
                    fn swap(mut a: Stock, b: Stock) { forward(mut a, b) }
                    """, [DiagnosticCodes.KeeperAssignedWhole], "replace"),
                ("keeper replacement through an interface limit", """
                    keeper K {
                        var n: Int
                    }
                    interface Reset {
                        mut fn reset()
                    }
                    record Box<T>: Reset {
                        item: T
                        other: T
                        mut fn reset() {
                            item = other
                        }
                    }
                    fn go<T: Reset>(mut b: T) {
                        mut b.reset()
                    }
                    fn main() {
                        var b = Box(item: K(n: 1), other: K(n: 2))
                        go(mut b)
                        let k = b.item
                        let n = with k { k.n }
                        print("{n}")
                    }
                    """, [DiagnosticCodes.KeeperAssignedWhole], "reset"),
                ("generic replacement of an Int", """
                    fn replace<T>(mut a: T, b: T) { a = b }
                    fn swap(mut a: Int, b: Int) { replace(mut a, b) }
                    """, None, null),
                ("a keeper field is not replaced as a whole", Stock + Holder + "fn main() {\n" + Make + "    var holder = Holder(stock: stock)\n    holder.stock = Stock(on_hand: 1, reserved: 0)\n}\n", [DiagnosticCodes.KeeperAssignedWhole], null),
                ("a keeper field assigned through a parameter outside with gives one error", Stock + Holder + "fn change(holder: Holder) {\n    holder.stock.on_hand = 3\n}\n\nfn main() {}\n", [DiagnosticCodes.KeeperReachedOutsideWith], "let stock = holder.stock"),
                ("with on a field path gives one error even when its body uses that path", Stock + Holder + "fn change(holder: Holder) -> Int {\n    with holder.stock {\n        holder.stock.on_hand = 3\n        mut holder.stock.take(1)\n        return holder.stock.on_hand\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.WithTargetNotAllowed], "let stock = holder.stock"),
                ("with on a var keeper gives one error even when its body changes fields", Stock + "fn main() {\n    var stock = Stock(on_hand: 10, reserved: 0)\n    with stock {\n        stock.on_hand = 3\n    }\n}\n", [DiagnosticCodes.WithTargetNotAllowed], "'var'"),
                ("comparing a holder of a keeper has no stray comma before colon", Stock + Holder + "fn main() {\n" + Make + "    let h = Holder(stock: stock)\n    print(\"{h == h}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "which holds a keeper: a keeper"),
                ("a list of keeper holders in contains has no stray comma before colon", Stock + Holder + "fn main() {\n" + Make + "    let hs = [Holder(stock: stock)]\n    print(\"{hs.contains(hs[0])}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "which holds a keeper: a keeper"),
                ("a record holding a keeper inserted in text keeps its comma", Stock + Holder + "fn main() {\n" + Make + "    print(\"{Holder(stock: stock)}\")\n}\n", [DiagnosticCodes.KeeperComparedOrPrinted], "which holds a keeper, cannot be inserted"),
                ("stored in fields, lists and maps", Stock + Holder + Count + "fn main() {\n" + Make + "    let holder = Holder(stock: stock)\n    let all = [stock, holder.stock]\n    let named = [\"tea\": stock]\n    let first = all[0]\n    print(\"{level(first)} {named.length}\")\n}\n", None, null),
            ]);
    }

    [Test]
    private static async Task Waiting_inside_with_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Load = "async fn load() -> Int {\n    return 5\n}\n\n";
        Rows(
            [
                ("await inside with", Stock + Load + "async fn main() {\n" + Make + "    with stock {\n        let n = await load()\n        stock.on_hand = n\n    }\n}\n", [DiagnosticCodes.WaitingInsideVisit], "move the 'await' after the 'with'"),
                ("await before with", Stock + Load + "async fn main() {\n" + Make + "    let n = await load()\n    with stock {\n        stock.on_hand = n\n    }\n}\n", None, null),
                ("await inside a with value", Stock + Load + "async fn main() {\n" + Make + "    let n = with stock {\n        await load()\n    }\n    print(\"{n}\")\n}\n", [DiagnosticCodes.WaitingInsideVisit], null),
                ("an async keeper function", "keeper Tally {\n    var n: Int\n\n    async fn read() -> Int {\n        return n\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.WaitingInsideVisit], "cannot be 'async'"),
                ("yield inside with", Stock + "fn levels(stock: Stock) -> Seq<Int> {\n    with stock {\n        yield stock.on_hand\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.WaitingInsideVisit], "'yield'"),
            ]);
        CheckedFile parallel = CheckText(Stock + Load + "async fn main() {\n" + Make + "    with stock {\n        await parallel { load(), load() }\n    }\n}\n");
        Check.True(parallel.AllDiagnostics.Count(d => d.Code == DiagnosticCodes.WaitingInsideVisit.Code) == 2, "await and parallel are both refused inside a visit: " + Codes(parallel));
    }

    [Test]
    private static async Task Nested_visits_are_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Two = "fn main() {\n" + Make + "    let other = Stock(on_hand: 1, reserved: 0)\n";
        Rows(
            [
                ("two keepers in one with", Stock + Two + "    with stock, other {\n        mut stock.take(1)\n        other.on_hand += 1\n    }\n}\n", None, null),
                ("a with inside a with", Stock + Two + "    with stock {\n        with other {\n            other.on_hand += 1\n        }\n    }\n}\n", [DiagnosticCodes.NestedVisit], "with a, b"),
                ("a call to a visiting function inside with", Stock + Count + Two + "    with stock {\n        print(\"{level(other)}\")\n    }\n}\n", [DiagnosticCodes.NestedVisit], "visits the keeper stock"),
                ("a call through another function", Stock + Count + "fn total(a: Stock) -> Int {\n    return level(a) + 1\n}\n\n" + Two + "    with stock {\n        print(\"{total(other)}\")\n    }\n}\n", [DiagnosticCodes.NestedVisit], "calls 'level', which visits the keeper stock"),
                ("a visiting function called outside with", Stock + Count + "fn main() {\n" + Make + "    print(\"{level(stock)}\")\n}\n", None, null),
                ("a keeper function that visits another keeper", "keeper Tally {\n    var n: Int\n\n    fn add(other: Tally) -> Int {\n        return with other {\n            other.n\n        }\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.NestedVisit], "the keeper 'Tally'"),
                ("a keeper function that calls a visiting function", Stock + Count + "keeper Tally {\n    var n: Int\n\n    fn add(stock: Stock) -> Int {\n        return n + level(stock)\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.NestedVisit], null),
                ("a call through an interface whose implementation visits", Stock + Count + "interface Reader {\n    fn read() -> Int\n}\n\nrecord Box: Reader {\n    stock: Stock\n\n    fn read() -> Int {\n        return level(stock)\n    }\n}\n\nfn peek(r: Reader, s: Stock) {\n    with s {\n        print(\"{r.read()}\")\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.NestedVisit], "through the interface 'Reader'"),
                ("a keeper function calls its own functions", Stock + "keeper Tally {\n    var n: Int\n\n    fn twice() -> Int {\n        return n * 2\n    }\n\n    mut fn grow() {\n        n = twice()\n    }\n}\n\nfn main() {}\n", None, null),
            ]);
    }

    [Test]
    private static async Task With_targets_are_checked(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Rows(
            [
                ("a parameter", Stock + Count + "fn main() {}\n", None, null),
                ("a field path", Stock + Holder + "fn main() {\n" + Make + "    let holder = Holder(stock: stock)\n    with holder.stock {\n        print(\"x\")\n    }\n}\n", [DiagnosticCodes.WithTargetNotAllowed], "let stock = holder.stock"),
                ("not a keeper", "fn main() {\n    let n = 3\n    with n {\n        print(\"x\")\n    }\n}\n", [DiagnosticCodes.WithTargetNotAllowed], "not a keeper"),
                ("a var", Stock + "fn main() {\n    var stock = Stock(on_hand: 10, reserved: 0)\n    with stock {\n        print(\"x\")\n    }\n}\n", [DiagnosticCodes.WithTargetNotAllowed], "'var'"),
                ("a loop value", Stock + "fn main() {\n" + Make + "    for item in [stock] {\n        with item {\n            print(\"x\")\n        }\n    }\n}\n", [DiagnosticCodes.WithTargetNotAllowed], "let item_now = item"),
                ("a mut parameter", Stock + "fn f(mut stock: Stock) {\n    with stock {\n        print(\"x\")\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.WithTargetNotAllowed], "'mut'"),
                ("an unknown name", "fn main() {\n    with stock {\n        print(\"x\")\n    }\n}\n", [DiagnosticCodes.UnknownName], null),
            ]);
        CheckedFile twice = CheckText(Stock + "fn main() {\n" + Make + "    with stock, stock {\n        print(\"x\")\n    }\n}\n");
        Diagnostic error = Only(twice, DiagnosticCodes.WithTargetTwice);
        Check.True(error.Fixes.Single().IsMachineSafe, "removing the second name is safe");
        string repaired = ApplySafeFixes(twice);
        Check.Contains("with stock {", repaired);
        Accepted(CheckText(repaired));
    }

    [Test]
    private static async Task Visiting_is_a_side_effect(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Rows(
            [
                ("a requires calling a visiting function", Stock + Count + "fn check(stock: Stock) -> Int\n    requires level(stock) > 0\n{\n    return 1\n}\n\nfn main() {}\n", [DiagnosticCodes.PromiseHasSideEffect], "visits the keeper stock"),
                ("a with inside a requires", Stock + "fn check(stock: Stock) -> Int\n    requires with stock { stock.on_hand } > 0\n{\n    return 1\n}\n\nfn main() {}\n", [DiagnosticCodes.KeeperInPromise], null),
                ("a keeper function's own promises read its fields", "keeper Tally {\n    var n: Int\n\n    mut fn take(k: Int)\n        requires k <= n\n        ensures n == old(n) - k\n    {\n        n -= k\n    }\n\n    fn left() -> Int\n        ensures result == n\n    {\n        return n\n    }\n}\n\nfn main() {}\n", None, null),
                ("a keeper function's promise calls its keeper's function", "keeper Tally {\n    var n: Int\n\n    fn left() -> Int {\n        return n\n    }\n\n    mut fn take(k: Int)\n        requires k <= left()\n    {\n        n -= k\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.PromiseHasSideEffect], "visits the keeper Tally"),
                ("an invariant over the fields", "keeper Tally {\n    var n: Int\n    var limit: Int\n\n    invariant n >= 0 and n <= limit\n}\n\nfn main() {}\n", None, null),
                ("an invariant that is not a Bool", "keeper Tally {\n    var n: Int\n\n    invariant n + 1\n}\n\nfn main() {}\n", [DiagnosticCodes.TypeMismatch], null),
                ("an invariant with a side effect", "fn noisy(n: Int) -> Bool {\n    print(\"checking\")\n    return n > 0\n}\n\nkeeper Tally {\n    var n: Int\n\n    invariant noisy(n)\n}\n\nfn main() {}\n", [DiagnosticCodes.PromiseHasSideEffect], "keeper's invariant"),
                ("an inline function with a with", Stock + "fn main() {\n" + Make + "    let read = fn() -> Int { with stock { stock.on_hand } }\n    print(\"{read()}\")\n}\n", [DiagnosticCodes.VisitInFunctionValue], null),
                ("an inline function calling a visiting function", Stock + Count + "fn main() {\n" + Make + "    let read = fn() -> Int { level(stock) }\n    print(\"{read()}\")\n}\n", [DiagnosticCodes.VisitInFunctionValue], "visits the keeper stock"),
                ("a visiting function passed as a value", Stock + Count + "fn apply(f: fn(Stock) -> Int, s: Stock) -> Int {\n    return f(s)\n}\n\nfn main() {\n" + Make + "    print(\"{apply(level, stock)}\")\n}\n", [DiagnosticCodes.VisitInFunctionValue], "visits the keeper stock"),
                ("a loop invariant inside with reads the keeper", Stock + "fn drain(stock: Stock) {\n    with stock {\n        while stock.on_hand > 0\n            invariant stock.on_hand >= 0\n        {\n            stock.on_hand -= 1\n        }\n    }\n}\n\nfn main() {}\n", [DiagnosticCodes.KeeperInPromise], null),
                ("a promise reads a keeper through a parameter", Stock + "fn check(stock: Stock) -> Int\n    requires stock.on_hand > 0\n{\n    return 1\n}\n\nfn main() {}\n", [DiagnosticCodes.KeeperInPromise], null),
            ]);
    }

    [Test]
    private static async Task With_gives_a_value_and_may_exit_early(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Rows(
            [
                ("a with value in a let and a return", Stock + Count + "fn main() {\n" + Make + "    let n = with stock {\n        let left = stock.available()\n        left + 1\n    }\n    print(\"{n} {level(stock)}\")\n}\n", None, null),
                ("a with value of the wrong type", Stock + "fn main() {\n" + Make + "    let t: Text = with stock {\n        stock.on_hand\n    }\n    print(t)\n}\n", [DiagnosticCodes.TypeMismatch], null),
                ("a with value that never gives one", Stock + "fn f(stock: Stock) -> Int {\n    let n = with stock {\n        return 1\n    }\n    return n\n}\n\nfn main() {}\n", [DiagnosticCodes.NoValueToUse], null),
                ("return from inside with", Stock + "fn f(stock: Stock) -> Int {\n    with stock {\n        if stock.on_hand > 5 {\n            return 1\n        }\n    }\n\n    return 0\n}\n\nfn main() {}\n", None, null),
                ("a with that always returns ends the function", Stock + "fn f(stock: Stock) -> Int {\n    with stock {\n        return stock.on_hand\n    }\n}\n\nfn main() {}\n", None, null),
                ("break and continue inside with", Stock + "fn main() {\n" + Make + "    for i in 0..3 {\n        with stock {\n            if stock.on_hand > i {\n                continue\n            }\n\n            break\n        }\n    }\n}\n", None, null),
                ("question mark inside with", Stock + "fn half(n: Int) -> Int? {\n    if n % 2 == 0 {\n        return Some(n / 2)\n    }\n\n    return None\n}\n\nfn f(stock: Stock) -> Int? {\n    let h = with stock {\n        half(stock.on_hand)?\n    }\n    return Some(h)\n}\n\nfn main() {}\n", None, null),
                ("a with as the last line of an if value", Stock + "fn f(stock: Stock, quick: Bool) -> Int {\n    let n = if quick {\n        0\n    } else {\n        with stock {\n            stock.on_hand\n        }\n    }\n    return n\n}\n\nfn main() {}\n", None, null),
                ("a value handed over inside with is used up", Stock + "fn keep(owned xs: List<Int>) {\n    print(\"{xs.length}\")\n}\n\nfn main() {\n" + Make + "    let xs = [1, 2]\n    with stock {\n        keep(owned xs)\n    }\n    print(\"{xs.length}\")\n}\n", [DiagnosticCodes.UsedAfterHandedOver], null),
                ("lines after a with that always leaves never run", Stock + "fn f(stock: Stock) -> Int {\n    with stock {\n        return 1\n    }\n    print(\"never\")\n}\n\nfn main() {}\n", [DiagnosticCodes.LineNeverRuns], null),
            ]);
    }

    [Test]
    private static async Task Pub_keepers(CancellationToken cancellationToken)
    {
        await CaseRows.RunAsync(
            [
                ("a public keeper used from another file", async token => AcceptedProgram(await LoadAsync("pub_keeper", token).ConfigureAwait(false))),
                ("check reaches proof analysis for an imported keeper", async token =>
                {
                    string app = Path.Combine(Repo.Root, "tests", "F30-keepers", "Samples", "pub_keeper", "app.agni");
                    ProcessResult result = await Tooling.Agni.RunAsync(token, "check", app, "--json").ConfigureAwait(false);
                    Check.Equal(0, result.ExitCode, result.Output + result.Error);
                    Check.Contains("\"status\":\"checked\"", result.Output);
                }),
                ("imported invariant arithmetic is checked at the visit", async token =>
                {
                    using Tooling.CliKit kit = Tooling.CliKit.Open("imported-invariant");
                    string app = await kit.WriteAsync("app.agni", """
                        use store

                        fn main() {
                            let d = store.make()
                            with d {
                                d.a = 9223372036854775807
                            }
                        }
                        """, token).ConfigureAwait(false);
                    await kit.WriteAsync("store.agni", await File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F30-keepers", "Samples", "imported_invariant", "store.agni"), token).ConfigureAwait(false), token).ConfigureAwait(false);
                    ProcessResult result = await kit.AgniAsync(token, "verify", app, "--all-proved", "--json").ConfigureAwait(false);
                    Check.Equal(1, result.ExitCode, result.Output + result.Error);
                    using JsonDocument report = JsonDocument.Parse(result.Output);
                    JsonElement site = report.RootElement.GetProperty("arithmetic").EnumerateArray()
                        .Single(check => check.GetProperty("function").GetString() == "app.main");
                    Check.Equal("Broken", site.GetProperty("verdict").GetString());
                    Check.Equal("app.agni", site.GetProperty("file").GetString());
                    Check.Equal(7, site.GetProperty("line").GetInt32());
                }),
                ("a private keeper in a public signature", async token => OnlyInProgram(await LoadAsync("private_keeper", token).ConfigureAwait(false), DiagnosticCodes.PublicSignaturePrivateType, "store.agni")),
                ("a visit inside a visit, through an interface of another file", async token =>
                {
                    const string Quiet = "return 1";
                    foreach ((string body, int exit) in (ValueTuple<string, int>[])[("return with c { c.n }", 1), (Quiet, 0)])
                    {
                        using Tooling.CliKit kit = Tooling.CliKit.Open("keeper-interface");
                        await kit.WriteAsync("w.agni", "pub keeper Counter {\n    var n: Int\n}\n\n" + IntentLine + "pub interface Reader {\n    " + IntentLine + "    fn read(c: Counter) -> Int\n}\n", token).ConfigureAwait(false);
                        await kit.WriteAsync("v.agni", "use w\n\nrecord Other {\n    fn read(c: w.Counter) -> Int {\n        return with c { c.n }\n    }\n}\n\nrecord Plain: w.Reader {\n    fn read(c: w.Counter) -> Int {\n        " + body + "\n    }\n}\n\n" + IntentLine + "pub fn make() -> w.Reader {\n    return Plain\n}\n", token).ConfigureAwait(false);
                        string app = await kit.WriteAsync("app.agni", "use w\nuse v\n\nfn main() {\n    let c = w.Counter(n: 1)\n    let r = v.make()\n    with c {\n        print(\"{r.read(c)}\")\n    }\n}\n", token).ConfigureAwait(false);
                        ProcessResult result = await kit.AgniAsync(token, "check", app).ConfigureAwait(false);
                        Check.Equal(exit, result.ExitCode, body + ": " + result.Output + result.Error);
                        Check.True(exit == 0 || result.Error.Contains("AGNI3404", StringComparison.Ordinal), result.Error);
                    }
                }),
                ("a sequence that visits, read inside with", async token =>
                {
                    foreach ((string loop, int exit) in (ValueTuple<string, int>[])[("for _ in s {}", 1), ("let _ = s.to_list()", 1), ("let _ = first(s)", 1), ("for _ in f(c) {}", 1), ("for _ in quiet() {}", 0)])
                    {
                        using Tooling.CliKit kit = Tooling.CliKit.Open("keeper-sequence");
                        string app = await kit.WriteAsync("app.agni", "keeper Counter {\n    var n: Int\n}\n\nfn drain(c: Counter) -> Seq<Int> {\n    with c {\n        c.n = 0\n    }\n    yield 1\n}\n\nfn quiet() -> Seq<Int> {\n    yield 1\n}\n\nfn first(s: Seq<Int>) -> Int\n    requires s.to_list().length == 1\n{\n    return 1\n}\n\nfn look(c: Counter, s: Seq<Int>) -> Int {\n    let f = " + (loop.Contains("f(c)", StringComparison.Ordinal) ? "drain" : "quiet") + "\n    with c {\n        c.n = 1\n        " + loop + "\n        return 100 / c.n\n    }\n}\n\nfn main() {\n    let c = Counter(n: 0)\n    print(\"{look(c, drain(c))}\")\n}\n", token).ConfigureAwait(false);
                        ProcessResult result = await kit.AgniAsync(token, "check", app).ConfigureAwait(false);
                        Check.Equal(exit, result.ExitCode, loop + ": " + result.Output + result.Error);
                        Check.True(exit == 0 || result.Error.Contains("AGNI3404", StringComparison.Ordinal), result.Error);
                    }
                }),
                ("an imported visiting function inside with", async token => OnlyInProgram(await LoadAsync("imported_visit", token).ConfigureAwait(false), DiagnosticCodes.NestedVisit, "app.agni")),
            ],
            cancellationToken).ConfigureAwait(false);
        Rows(
            [
                ("a public function takes and gives a keeper", "pub keeper Tally {\n    var n: Int\n}\n\n" + IntentLine + "pub fn make() -> Tally {\n    return Tally(n: 0)\n}\n\n" + IntentLine + "pub fn read(t: Tally) -> Int {\n    return with t {\n        t.n\n    }\n}\n\nfn main() {}\n", None, null),
            ]);
    }

    private static Task<CheckedProgram> LoadAsync(string folder, CancellationToken cancellationToken) =>
        ProgramLoader.LoadAsync(Path.Combine(Repo.Root, "tests", "F30-keepers", "Samples", folder, "app.agni"), cancellationToken);

    private static void AcceptedProgram(CheckedProgram program) =>
        Check.True(!program.AllDiagnostics.Any(), string.Join("\n", program.AllDiagnostics.Select(d => d.Code + " " + d.Message)));

    private static void OnlyInProgram(CheckedProgram program, DiagnosticCodeInfo code, string file)
    {
        Diagnostic[] all = [.. program.AllDiagnostics];
        Check.True(all.Length == 1 && all[0].Code == code.Code, $"expected one {code.Code}: " + string.Join("\n", all.Select(d => d.Code + " " + d.Message)));
        Check.Equal(file, Path.GetFileName(all[0].Location.File.Path));
    }

    private static void Rows((string Label, string Source, DiagnosticCodeInfo[] Codes, string? Says)[] rows)
    {
        foreach ((string label, string source, DiagnosticCodeInfo[] codes, string? says) in rows)
        {
            try
            {
                CheckedFile file = CheckText(source);
                Check.Equal(string.Join(",", codes.Select(c => c.Code)), Codes(file), DiagnosticText.Format(file.AllDiagnostics));
                if (says is not null)
                {
                    Check.Contains(says, file.AllDiagnostics.First().Message);
                }
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{label}: {exception.Message}", exception);
            }
        }
    }
}
