using Agni.Core;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Keepers;

internal static class KeeperRunTests
{
    private const string Stock =
        "keeper Stock {\n    var on_hand: Int\n    var reserved: Int\n\n    invariant on_hand >= 0\n    invariant reserved <= on_hand\n\n"
        + "    fn available() -> Int {\n        return on_hand - reserved\n    }\n\n    mut fn take(count: Int) {\n        on_hand -= count\n    }\n}\n\n";

    private const string Make = "    let stock = Stock(on_hand: 10, reserved: 0)\n";

    [Test]
    private static async Task Lowering_prints(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, string Function, string Printed)[] rows =
        [
            (
                "making a keeper checks its invariants on the given values",
                Stock + "fn make(n: Int) -> Stock {\n    return Stock(on_hand: n, reserved: 0)\n}\n\nfn main() {}\n",
                "make",
                "fn make(n: Int) -> Stock\n  local temporary $t1: Stock\n  set $t1 = (KeeperMake n 0)\n  check keepermade (GreaterEqual n 0)\n  check keepermade (LessEqual 0 n)\n  return $t1\n"),
            (
                "a visit enters, reads and writes fields, checks and leaves",
                Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n        stock.on_hand += 1\n    }\n}\n",
                "main",
                "fn main() -> Nothing\n  local temporary $t1: Stock\n  local let stock: Stock\n  local temporary $t2: Int\n  set $t1 = (KeeperMake 10 0)\n  check keepermade (GreaterEqual 10 0)\n  check keepermade (LessEqual 0 10)\n  set stock = $t1\n  do (KeeperEnter stock)\n  do (call Stock.take stock 3)\n  set $t2 = (AddInt (KeeperGet stock 0) 1)\n  do (KeeperSet stock 0 $t2)\n  check keepervisitend (GreaterEqual (KeeperGet stock 0) 0)\n  check keepervisitend (LessEqual (KeeperGet stock 1) (KeeperGet stock 0))\n  do (KeeperLeave stock)\n  return\n"),
            (
                "a return inside a visit checks and leaves first",
                Stock + "fn level(stock: Stock) -> Int {\n    with stock {\n        return stock.on_hand\n    }\n}\n\nfn main() {}\n",
                "level",
                "fn level(stock: Stock) -> Int\n  local temporary $t1: Int\n  do (KeeperEnter stock)\n  set $t1 = (KeeperGet stock 0)\n  check keepervisitend (GreaterEqual (KeeperGet stock 0) 0)\n  check keepervisitend (LessEqual (KeeperGet stock 1) (KeeperGet stock 0))\n  do (KeeperLeave stock)\n  return $t1\n"),
            (
                "a mut keeper function gets the keeper as a plain receiver",
                Stock + "fn main() {}\n",
                "Stock.take",
                "fn Stock.take($self: Stock, count: Int) -> Nothing\n  do (KeeperSet $self 0 (SubtractInt (KeeperGet $self 0) count))\n  return\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CoreProgram program = CoreKit.Lower(row.Source, "keepers.agni");
                Check.Equal(row.Printed, CoreKit.Printed(program, row.Function), "printed core form");
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Interpreter_runs_visits_and_checks_invariants(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            (
                "fields and functions inside a visit",
                Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(3)\n        stock.reserved = 1\n        stock.on_hand += 2\n"
                + "        print(\"{stock.available()} {stock.on_hand}\")\n    }\n}\n",
                "8 9\n"),
            (
                "with gives a value, also as an if branch and after return",
                Stock + "fn level(stock: Stock) -> Int {\n    return with stock {\n        stock.on_hand\n    }\n}\n\n"
                + "fn pick(stock: Stock, big: Bool) -> Int {\n    let n = if big {\n        with stock {\n            stock.on_hand * 2\n        }\n    } else {\n        0\n    }\n    return n\n}\n\n"
                + "fn main() {\n" + Make + "    let twice = with stock {\n        mut stock.take(4)\n        stock.on_hand * 2\n    }\n"
                + "    print(\"{twice} {level(stock)} {pick(stock, true)} {pick(stock, false)}\")\n}\n",
                "12 6 12 0\n"),
            (
                "a keeper is one shared handle, also inside a record and a list",
                "keeper Counter {\n    var n: Int\n}\n\nrecord Holder {\n    counter: Counter\n}\n\n"
                + "fn bump(c: Counter) {\n    with c {\n        c.n += 1\n    }\n}\n\n"
                + "fn main() {\n    let a = Counter(n: 0)\n    let holder = Holder(counter: a)\n    let all = [a, a]\n    bump(a)\n"
                + "    let inner = holder.counter\n    bump(inner)\n    let first = all[0]\n    bump(first)\n    let seen = with a {\n        a.n\n    }\n    print(\"{seen}\")\n}\n",
                "3\n"),
            (
                "two keepers in one visit",
                Stock + "fn move(from: Stock, to: Stock, count: Int) {\n    with from, to {\n        from.on_hand -= count\n        to.on_hand += count\n    }\n}\n\n"
                + "fn main() {\n    let a = Stock(on_hand: 10, reserved: 0)\n    let b = Stock(on_hand: 1, reserved: 0)\n    move(a, b, 4)\n"
                + "    let both = with a, b {\n        \"{a.on_hand} {b.on_hand}\"\n    }\n    print(both)\n}\n",
                "6 5\n"),
            (
                "a list read out of a visit keeps its value",
                "keeper Log {\n    var items: List<Int>\n}\n\n"
                + "fn main() {\n    let log = Log(items: [1])\n    let before = with log {\n        mut log.items.push(2)\n        log.items\n    }\n"
                + "    with log {\n        mut log.items.push(3)\n    }\n    let after = with log {\n        log.items\n    }\n    print(\"{before} {after}\")\n}\n",
                "[1, 2] [1, 2, 3]\n"),
            (
                "an invariant that calls a function holds after a mut function",
                "fn ordered(low: Int, high: Int) -> Bool {\n    return low <= high\n}\n\n"
                + "keeper Span {\n    var low: Int\n    var high: Int\n\n    invariant ordered(low, high)\n\n"
                + "    mut fn widen(by: Int) {\n        low -= by\n        high += by\n    }\n}\n\n"
                + "fn main() {\n    let span = Span(low: 2, high: 3)\n    with span {\n        mut span.widen(2)\n        print(\"{span.low} {span.high}\")\n    }\n}\n",
                "0 5\n"),
            (
                "a keeper function's own promises are checked while it runs",
                "keeper Tally {\n    var n: Int\n\n    mut fn take(k: Int)\n        requires k <= n\n        ensures n == old(n) - k\n    {\n        n -= k\n    }\n}\n\n"
                + "fn main() {\n    let tally = Tally(n: 5)\n    with tally {\n        mut tally.take(2)\n        print(\"{tally.n}\")\n    }\n}\n",
                "3\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CoreKit.Run run = await CoreKit.RunAsync(row.Source, cancellationToken, path: "keepers.agni").ConfigureAwait(false);
                CoreKit.Finished(run);
                Check.Equal(row.Output, run.Output, "output");
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Invariant_stop_wording(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Stop)[] rows =
        [
            (
                "a new keeper that breaks its invariant",
                Stock + "fn main() {\n    let stock = Stock(on_hand: -1, reserved: 0)\n    print(\"made\")\n}\n",
                "Agni stopped the program: a new stock broke its promise invariant on_hand >= 0 at keepers.agni:18:17"),
            (
                "a visit that breaks the invariant when it ends",
                Stock + "fn main() {\n" + Make + "    with stock {\n        mut stock.take(11)\n    }\n    print(\"left\")\n}\n",
                "Agni stopped the program: a visit to stock broke its promise invariant on_hand >= 0 at keepers.agni:21:5"),
            (
                "a visit that breaks the second invariant on a return",
                Stock + "fn hold(stock: Stock) {\n    with stock {\n        stock.reserved = 20\n        return\n    }\n}\n\nfn main() {\n" + Make + "    hold(stock)\n    print(\"left\")\n}\n",
                "Agni stopped the program: a visit to stock broke its promise invariant reserved <= on_hand at keepers.agni:20:9"),
            (
                "a keeper function's requires on a field is checked at the call",
                "keeper Tally {\n    var n: Int\n\n    mut fn take(k: Int)\n        requires k <= n\n        ensures n == old(n) - k\n    {\n        n -= k\n    }\n}\n\n"
                + "fn main() {\n    let tally = Tally(n: 1)\n    with tally {\n        mut tally.take(2)\n    }\n    print(\"left\")\n}\n",
                "Agni stopped the program: the caller broke the promise requires k <= n of Tally.take at keepers.agni:15:13"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CoreKit.Run run = await CoreKit.RunAsync(row.Source, cancellationToken, path: "keepers.agni").ConfigureAwait(false);
                CoreKit.StoppedWith(run, row.Stop);
                Check.Equal(string.Empty, run.Output, "output before the stop");
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Every_exit_releases(CancellationToken cancellationToken)
    {
        const string Again = "    let last = with stock {\n        stock.on_hand\n    }\n    print(\"{last}\")\n";
        (string Label, string Source, string Output)[] rows =
        [
            (
                "a return from inside a visit",
                Stock + "fn take_some(stock: Stock, count: Int) -> Bool {\n    with stock {\n        if count > stock.on_hand {\n            return false\n        }\n"
                + "        mut stock.take(count)\n        return true\n    }\n}\n\n"
                + "fn main() {\n" + Make + "    print(\"{take_some(stock, 4)} {take_some(stock, 40)} {take_some(stock, 6)}\")\n" + Again + "}\n",
                "true false true\n0\n"),
            (
                "a break from inside a visit",
                Stock + "fn main() {\n" + Make + "    var rounds = 0\n    while true {\n        with stock {\n            if stock.on_hand < 3 {\n                break\n            }\n"
                + "            mut stock.take(3)\n        }\n        rounds += 1\n    }\n    print(\"{rounds}\")\n" + Again + "}\n",
                "3\n1\n"),
            (
                "a continue from inside a visit",
                Stock + "fn main() {\n" + Make + "    for i in 0..5 {\n        with stock {\n            if i % 2 == 0 {\n                continue\n            }\n"
                + "            mut stock.take(i)\n        }\n    }\n" + Again + "}\n",
                "6\n"),
            (
                "a question mark from inside a visit",
                Stock + "fn half(n: Int) -> Int? {\n    if n % 2 == 0 {\n        return Some(n / 2)\n    }\n    return None\n}\n\n"
                + "fn take_half(stock: Stock, n: Int) -> Int? {\n    with stock {\n        let count = half(n)?\n        mut stock.take(count)\n        return Some(stock.on_hand)\n    }\n}\n\n"
                + "fn main() {\n" + Make + "    print(\"{take_half(stock, 3)} {take_half(stock, 4)}\")\n" + Again + "}\n",
                "None Some(8)\n8\n"),
            (
                "a value given by a visit inside a loop",
                Stock + "fn main() {\n" + Make + "    var total = 0\n    for i in 0..3 {\n        total += with stock {\n            mut stock.take(1)\n            stock.on_hand\n        }\n    }\n"
                + "    print(\"{total}\")\n" + Again + "}\n",
                "24\n7\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                CoreKit.Run run = await CoreKit.RunAsync(row.Source, cancellationToken, path: "keepers.agni").ConfigureAwait(false);
                CoreKit.Finished(run);
                Check.Equal(row.Output, run.Output, "output");
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }
}
