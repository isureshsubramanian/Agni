using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryCallerTests
{
    internal const string Caller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            return shop.keep(4)
        }

        fn main() {
            print("{answer()}")
        }

        """;

    internal static readonly string Library = """
        INTENT Keeps the argument.
        pub fn keep(n: Int) -> Int
            requires n >= 0
            ensures result == n
        {
            return n
        }

        pub record Ticket {
            amount: Int
        }

        pub choice Size {
            Small
            Large(amount: Int)
        }

        INTENT Makes a ticket.
        pub fn ticket(n: Int) -> Ticket {
            return Ticket(amount: n)
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private static readonly string RangeLibrary = """
        pub type Qty = Int where value >= 1 and value <= 10
        pub record Line { qty: Qty }
        pub choice Label { Plain }

        INTENT Returns a quantity.
        pub fn keep_qty(q: Qty) -> Qty
            ensures result == q
        {
            return q
        }

        INTENT Returns the supplied lines.
        pub fn lines(items: List<Line>) -> List<Line> { return items }

        INTENT Returns numbers, words and labels at runtime.
        pub fn numbers(items: List<Int>) -> List<Int> { return items }
        INTENT Returns words.
        pub fn words(items: List<Text>) -> List<Text> { return items }
        INTENT Returns labels.
        pub fn labels(items: List<Label>) -> List<Label> { return items }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string RangeCaller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            let qty: shop.Qty = shop.keep_qty(4)
            return qty
        }

        fn main() {
            let lines = shop.lines([shop.Line(qty: answer())])
            print("{lines[0].qty}")
            print("{shop.numbers([1]).length}")
            print("{shop.words(["tea"]).length}")
            print("{shop.labels([shop.Plain]).length}")
        }

        """;

    internal static readonly string WaitLibrary = """
        foreign "System.Threading.Tasks.Task" {
            async fn Delay(milliseconds: Int)
        }

        pub record Ticket {
            amount: Int
        }

        INTENT Waits, then returns the argument.
        pub async fn later(n: Int) -> Int
            requires n >= 0
            ensures result == n
        {
            await Delay(1)
            return n
        }

        INTENT Waits and gives nothing back.
        pub async fn pause() {
            await Delay(1)
        }

        INTENT Waits, then gives a list.
        pub async fn counts(n: Int) -> List<Int> {
            await Delay(1)
            return [n, n + 1]
        }

        INTENT Waits, then gives a record.
        pub async fn ticket_later(n: Int) -> Ticket {
            await Delay(1)
            return Ticket(amount: n)
        }

        INTENT Waits two times.
        pub async fn twice(n: Int) -> Int {
            let first = await later(n)
            await Delay(1)
            return first + await later(n)
        }

        INTENT Overflows after the wait.
        pub async fn grow(n: Int) -> Int {
            await Delay(1)
            return n * 9223372036854775807
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string WaitCaller = """
        use package "Shop"

        async fn main() {
            let a = await shop.later(3)
            await shop.pause()
            let c = await shop.counts(a)
            let t = await shop.ticket_later(a)
            print("{a} {c.length} {t.amount} {await shop.twice(4)}")
        }

        """;

    private const string WaitParallel = """
        use package "Shop"

        async fn main() {
            let (a, b) = await parallel { shop.later(5), shop.twice(2) }
            print("{a} {b}")
        }

        """;

    private const string WaitCallerBroken = """
        use package "Shop"

        async fn main() {
            let a = await shop.later(-1)
            print("{a}")
        }

        """;

    private const string WaitNoAwait = """
        use package "Shop"

        async fn main() {
            let a = shop.later(3)
            print("{a}")
        }

        """;

    private const string WaitProved = """
        use package "Shop"

        async fn answer() -> Int
            ensures result == 4
        {
            return await shop.later(4)
        }

        async fn main() {
            print("{await answer()}")
        }

        """;

    private const string GeneratedRun = """
        use package "Shop"

        fn f(x: Int) -> Int
            ensures result >= 0
        {
            if x < 0 {
                return x
            }
            return shop.keep(x)
        }

        fn main() {
            print("{f(1)}")
        }

        """;

    private const string UnprovedLimit = """
        use package "Shop"

        fn need_small(n: Int) -> Int
            requires n >= 0 and n <= 100
        {
            return n
        }

        fn main() {
            print("{need_small(shop.keep(4))}")
        }

        """;

    private const string PackageRun = """
        use package "Shop"

        fn pick(xs: List<Int>) -> Int
            ensures result >= -5
        {
            return 5
        }

        fn main() {
            print("{shop.keep(pick([1]))}")
        }

        """;

    private static readonly string RecordLibrary = """
        pub record Line {
            amount: Int

            fn raw() -> Int { return amount }

            INTENT Keeps the amount if it is nonnegative.
            pub fn total() -> Int
                requires amount >= 0
                ensures result == amount
            {
                return amount
            }

            INTENT Tells whether the line is free.
            pub fn is_free() -> Bool { return raw() == 0 }
        }
        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string RecordCaller = """
        use package "Shop"

        fn answer() -> Int
            ensures result == 4
        {
            let line = shop.Line(amount: 4)
            return line.total()
        }

        fn main() {
            print("{answer()}")
            let line = shop.Line(amount: 0)
            print("{line.is_free()}")
        }

        test "a packaged record function" {
            assert answer() == 4
        }
        """;

    private static readonly string InterfaceLibrary = """
        pub interface Priced {
            INTENT Gives the price in cents.
            fn price() -> Int
                ensures result >= 0
        }

        pub record Tea: Priced {
            cups: Int

            INTENT Gives the price in cents.
            fn price() -> Int
                ensures result >= 0
            {
                if cups < 0 or cups > 1000 {
                    return 0
                }
                return cups * 100
            }
        }

        INTENT Makes a tea order.
        pub fn tea(cups: Int) -> Tea {
            return Tea(cups: cups)
        }

        INTENT Gives the price of anything priced.
        pub fn cost(p: Priced) -> Int
            ensures result >= 0
        {
            return p.price()
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string InterfaceCaller = """
        use package "Shop"

        fn main() {
            print("{shop.tea(3).cups}")
            print("{shop.Tea(cups: 4).cups}")
        }

        """;

    private static readonly string TwoFileUnits = """
        pub type Qty = Int where value >= 1 and value <= 10

        pub record Line {
            name: Text
            qty: Qty
        }

        INTENT Tells whether a quantity is small.
        pub fn small(q: Qty) -> Bool {
            return q < 5
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private static readonly string TwoFileLibrary = """
        use units

        INTENT Makes a line.
        pub fn line(name: Text, q: units.Qty) -> units.Line {
            return units.Line(name: name, qty: q)
        }

        INTENT Counts the lines.
        pub fn count(lines: List<units.Line>) -> Int {
            return lines.length
        }

        INTENT Counts the rows.
        pub fn rows(xs: List<List<Int>>) -> Int {
            return xs.length
        }

        INTENT Keeps a small quantity.
        pub fn keep_small(q: units.Qty) -> Int
            requires q < 5
            ensures result == q
        {
            return q
        }

        INTENT Gives the rows back.
        pub fn same_rows(xs: List<List<units.Qty>>) -> List<List<units.Qty>> {
            return xs
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string TwoFileCaller = """
        use package "Shop"

        fn main() {
            let q: shop.Qty = 3
            let l = shop.line("tea", q)
            print("{l.name} {l.qty}")
            print("{shop.count([l])}")
            print("{shop.rows([[1], [2, 3]])}")
            print("{shop.same_rows([[q], [q, q]])[1].length}")
        }

        """;

    private const string InterfaceUser = """
        use package "Shop"

        record Mug: shop.Priced {
            size: Int

            fn price() -> Int
                ensures result >= 0
            {
                return 250
            }
        }

        fn through(p: shop.Priced) -> Int
            ensures result >= 0
        {
            return p.price()
        }

        fn main() {
            let t = shop.tea(3)
            print("{shop.cost(t)} {through(t)}")
            let m = Mug(size: 1)
            print("{shop.cost(m)} {through(m)}")
        }

        """;

    internal static readonly string UnsureInterfaceLibrary = InterfaceLibrary + """
        pub record Cup: Priced {
            cents: Int

            fn price() -> Int
                ensures result >= 0
            {
                var total = 0
                while total < cents and total < 1000 {
                    total = total + 1
                }
                return total
            }
        }

        """;

    private static readonly string PrivateInterfaceLibrary = UnsureInterfaceLibrary.Replace("pub record Cup", "record Cup", StringComparison.Ordinal) + """
        INTENT Makes a priced cup.
        pub fn cup(cents: Int) -> Priced {
            return Cup(cents: cents)
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private static readonly string PublicUnsureInterfaceLibrary = UnsureInterfaceLibrary.Replace(
        "    fn price() -> Int\n        ensures result >= 0\n    {\n        var total",
        "    " + new string('/', 2) + " Gives the price in cents.\n    pub fn price() -> Int\n    {\n        var total",
        StringComparison.Ordinal);

    private static readonly string DependencyInterfaceLibrary = InterfaceLibrary.Replace("price()", "price(q: Qty)", StringComparison.Ordinal)
        .Replace("p.price(q: Qty)", "p.price(1)", StringComparison.Ordinal)
        + "pub type Qty = Int where value >= 1 and value <= 10\n";

    private static readonly string FarInterfaceLibrary = string.Concat(Enumerable.Range(10, 20).Select(static n => "pub interface Filler" + n + " {\n    " + new string('/', 2) + " Gives a number.\n    fn number_of_the_filler(given: Int) -> Int\n        ensures result == given\n}\n\n"))
        + InterfaceLibrary + "\npub interface Turned {\n    " + new string('/', 2) + " Turns.\n    mut fn turn(n: Int)\n        ensures n == old(n)\n}\n\npub interface Asked {\n    " + new string('/', 2) + " Asks.\n    fn ask(n: Int) -> Int\n        requires n >= 0\n}\n";

    private const string FarMeter = """
        use package "Shop"

        record Tap: shop.Turned {
            at: Int

            mut fn turn(n: Int) {
                at = n
            }
        }

        fn main() {}
        """;

    private const string DependencyInterfaceMiddle = """
        use package "Shop"

        pub type Qty = Int where value >= 100 and value <= 200
        pub record Cup: shop.Priced {
            cents: Int

            fn price(q: shop.Qty) -> Int {
                return q
            }
        }

        """;

    private const string DependencyCollisionMiddle = """
        use package "Shop"
        use cart

        INTENT Keeps a quantity.
        pub fn keep(q: shop.Qty) -> Int { return q }

        """;

    private const string DependencyCollisionCart = """
        pub record Cart { qty: Int }

        INTENT Reads the cart.
        pub fn count(shop: Cart) -> Int
            requires shop.qty > 0
        {
            return shop.qty
        }

        """;

    private const string ThroughInterface = """
        use package "Shop"

        fn f(p: shop.Priced) -> Int
            ensures result >= 0
        {
            return p.price()
        }

        fn main() {
            print("{f(shop.tea(2))}")
        }

        """;

    private static readonly string CallbackLibrary = InterfaceLibrary.Replace("return p.price()", "let _ = p.price()\n    return 0", StringComparison.Ordinal) + """
        pub interface Named {
            INTENT Gives a label.
            fn label() -> Int
        }

        INTENT Reads the label of anything named.
        pub fn label_of(n: Named) -> Int
            ensures result >= 0
        {
            let _ = n.label()
            return 0
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private static readonly string HidingLibrary = CallbackLibrary + """
        record Hidden: Named {
            p: Priced

            fn label() -> Int {
                return p.price()
            }
        }

        INTENT Hides a priced value.
        pub fn hide(p: Priced) -> Named {
            return Hidden(p: p)
        }

        """.Replace("INTENT", new string('/', 2), StringComparison.Ordinal);

    private const string PackageCircle = """
        use package "Shop"

        record Provider: shop.Priced {
            next: shop.Priced

            fn price() -> Int {
                let _ = shop.cost(next)
                return 7
            }
        }

        record Plain: shop.Priced {
            fn price() -> Int {
                return 1
            }
        }

        fn ask(p: shop.Priced) -> Int {
            return p.price()
        }

        """;

    private const string EndlessCircle = """
        use package "Shop"

        record Provider: shop.Priced {
            fn price() -> Int {
                let _ = shop.cost(Provider)
                return 7
            }
        }

        fn main() {
            print("{Provider.price()}")
        }

        """;

    private const string BrokenMug = """
        use package "Shop"

        record Mug: shop.Priced {
            size: Int

            fn price() -> Int {
                if size < 0 {
                    return 0
                }
                return size - 1
            }
        }

        fn main() {
            print("{shop.cost(Mug(size: 0))}")
        }

        """;

    private const string OtherPackageMiddle = """
        use package "Shop"

        INTENT Doubles a quantity.
        pub fn twice(q: shop.Qty) -> Int
            ensures result == q * 2
        {
            return q * 2
        }

        INTENT Gives two copies of a line.
        pub fn pair(l: shop.Line) -> List<shop.Line> {
            return [l, l]
        }

        pub record Order {
            lines: List<shop.Line>
        }

        """;

    private const string OtherPackageCaller = """
        use package "middle"
        use package "Shop"

        fn main() {
            let lines = middle.pair(shop.Line(qty: 3))
            let order = middle.Order(lines: lines)
            print("{middle.twice(4)} {order.lines.length} {order.lines[1].qty}")
        }

        """;

    [Test(TimeoutSeconds = 240)]
    private static async Task Callers_are_checked_against_the_packaged_contract(CancellationToken cancellationToken)
    {
        (string Name, string Source, bool ReplaceSource, string Command, int Exit, string Expected)[] rows =
        [
            ("an interface promise proved by every package record is assumed and listed", ThroughInterface, true, "contracts", 0, "shop 1.0.0, Priced.price, ensures result >= 0 (Proved)"),
            ("an interface promise proved by every package record proves the caller", ThroughInterface, true, "verify", 0, "Proved    main.f  ensures result >= 0"),
            ("an interface promise a package record leaves not sure is not assumed", ThroughInterface, true, "verify", 0, "not sure  main.f  ensures result >= 0"),
            ("a private provider returned by a public factory blocks interface proof", ThroughInterface.Replace("shop.tea(2)", "shop.cup(2)", StringComparison.Ordinal), false, "verify", 0, "not sure  main.f  ensures result >= 0"),
            ("an unproved interface promise is listed", ThroughInterface, true, "contracts", 0, "shop 1.0.0, Priced.price, ensures result >= 0 (Guarded)"),
            ("a wrapper cannot publish an unproved dispatch assumption", ThroughInterface.Replace("return p.price()", "return shop.cost(p)", StringComparison.Ordinal), true, "verify", 0, "not sure  main.f  ensures result >= 0"),
            ("a direct record call cannot assume an unproved inherited promise", ThroughInterface.Replace("p: shop.Priced", "p: shop.Cup", StringComparison.Ordinal).Replace("shop.tea(2)", "shop.Cup(cents: 2)", StringComparison.Ordinal), true, "verify", 0, "not sure  main.f  ensures result >= 0"),
            ("a direct record call uses a proved inherited promise", ThroughInterface.Replace("p: shop.Priced", "p: shop.Tea", StringComparison.Ordinal), true, "verify", 0, "Proved    main.f  ensures result >= 0"),
            ("a direct record call lists an unproved inherited promise", ThroughInterface.Replace("p: shop.Priced", "p: shop.Cup", StringComparison.Ordinal).Replace("shop.tea(2)", "shop.Cup(cents: 2)", StringComparison.Ordinal), true, "contracts", 0, "shop 1.0.0, Cup.price, ensures result >= 0 (from Priced) (Guarded)"),
            ("a dependency interface uses its own Qty", "use package \"middle\"\nuse package \"Shop\"\nfn amount(p: shop.Priced) -> Int { return p.price(2) }\nfn main() { print(\"{amount(middle.Cup(cents: 3))}\") }\n", false, "run", 0, "2\n"),
            ("a dependency qualifier does not capture a parameter in another file", "use package \"middle\"\nfn main() { print(\"{middle.count(middle.Cart(qty: 3))} {middle.keep(2)}\") }\n", false, "run", 0, "3 2\n"),
            ("a circle through a package is not proved", PackageCircle, true, "verify", 0, "not sure  main.Provider.price  ensures result >= 0 (from Priced) the promise holds whenever the function finishes, but that it always finishes is not proved: it may call itself through an interface"),
            ("a circle through a package is only bounded", PackageCircle, true, "verify --bounded 2", 0, "Bounded 2   main.Provider.price  ensures result >= 0 (from Priced)"),
            ("an endless circle through a package stops", EndlessCircle, false, "run", 70, "Agni stopped the program: out of stack: calls nested too deep in "),
            ("a package call given another record is no circle", PackageCircle.Replace("shop.cost(next)", "shop.cost(Plain)", StringComparison.Ordinal), true, "verify", 0, "Proved    main.Provider.price  ensures result >= 0 (from Priced)"),
            ("a package call that cannot receive the record is no circle", PackageCircle.Replace("next: shop.Priced", "next: shop.Named", StringComparison.Ordinal).Replace("shop.cost(next)", "shop.label_of(next)", StringComparison.Ordinal), true, "verify", 0, "Proved    main.Provider.price  ensures result >= 0 (from Priced)"),
            ("proved without source", Caller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("compiled confirmation keeps a broken package caller", "use package \"Shop\"\nfn f(x: shop.Qty) -> Int\n    ensures false\n{ return x }\n", false, "verify --compiled", 1, "Broken    main.f  ensures false"),
            ("saved confirmation keeps a broken caller using two packages", "use package \"Shop\"\nuse package \"middle\"\nfn f(x: shop.Qty) -> Int\n    ensures false\n{ return x }\n", false, "verify --save", 1, "Broken    main.f  ensures false"),
            ("caller breaks requires", Caller.Replace("keep(4)", "keep(-1)", StringComparison.Ordinal), false, "verify", 1, "Broken    shop.keep  requires n >= 0"),
            ("plain runtime call and public data", Caller.Replace("print(\"{answer()}\")", "print(\"{shop.ticket(answer()).amount}\")\n    print(\"{shop.Ticket(amount: 7).amount}\")\n    print(\"{shop.Large(amount: 9)}\")", StringComparison.Ordinal), false, "run", 0, "4\n7\n"),
            ("range and list signatures run", RangeCaller, true, "run", 0, "4\n1\n1\n1\n"),
            ("range return keeps proved ensures", RangeCaller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("range argument is checked in caller", RangeCaller.Replace("keep_qty(4)", "keep_qty(0)", StringComparison.Ordinal), true, "check", 1, "does not fit Qty"),
            ("guarded record ensures are ignored", RecordCaller, true, "verify", 0, "not sure  main.answer  ensures result == 4"),
            ("record ensures without source", RecordCaller, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("record receiver breaks requires", RecordCaller.Replace("amount: 4", "amount: -1", StringComparison.Ordinal), true, "verify", 1, "Broken    shop.Line.total  requires amount >= 0"),
            ("record requires stops at runtime", RecordCaller.Replace("amount: 4", "amount: -1", StringComparison.Ordinal), true, "run", 70, "requires amount >= 0 of shop.Line.total"),
            ("record functions run with and without requires", RecordCaller, true, "run", 0, "4\ntrue"),
            ("older dotted DLL entries still run", RecordCaller, true, "run", 0, "4\ntrue"),
            ("record functions work in compiled tests", RecordCaller, true, "test", 0, "a packaged record function"),
            ("record functions link in a build", RecordCaller, true, "build", 0, "into bin/" + global::Agni.Emit.NativeOutput.FileName("main") + "."),
            ("a private record function is not pub", RecordCaller.Replace("line.total()", "line.raw()", StringComparison.Ordinal), true, "check", 1, "'raw' inside 'shop.Line' is not pub"),
            ("an unknown record function stays unknown", RecordCaller.Replace("line.total()", "line.missing()", StringComparison.Ordinal), true, "check", 1, "The record 'shop.Line' has no function named 'missing'."),
            ("package helper fits stay in the package", "use package \"Shop\"\nfn main() {}\n", false, "verify --all-proved --json", 0, string.Empty),
            ("re-verify a library with a failing call in a test", Caller, false, "verify --libraries", 0, "Proved    main.answer  ensures result == 4"),
            ("unproved ensures are ignored", Caller, false, "verify", 0, "not sure  main.answer  ensures result == 4"),
            ("the checker does not run package code", PackageRun, false, "verify", 0, "main.main() was run, but it calls package code the checker does not run, so it is not reported as broken"),
            ("generated inputs that reach package code are skipped, others are tried", GeneratedRun, false, "test --generated", 1, "BROKEN      f  (failed on input"),
            ("generated inputs that reach package code are counted apart", GeneratedRun.Replace("return x\n", "return 0\n", StringComparison.Ordinal), false, "test --generated", 0, "more reached package code, which the checker does not run)"),
            ("an unproved package promise gives no limit", UnprovedLimit, false, "verify", 0, "it depends on what shop.keep returns, which has no known lower limit: no Proved promise of the package gives one"),
            ("types from a second library file run", TwoFileCaller, true, "run", 0, "tea 3\n1\n2\n2\n"),
            ("a second-file range type refuses an out-of-range value", TwoFileCaller.Replace("shop.line(\"tea\", q)", "shop.line(\"tea\", 11)", StringComparison.Ordinal), true, "check", 1, "The value 11 does not fit Qty"),
            ("a same-file promise on a second-file type is kept", TwoFileCaller.Replace("print(\"{l.name} {l.qty}\")", "print(\"{shop.keep_small(7)}\")", StringComparison.Ordinal), true, "run", 70, "the caller broke the promise requires q < 5 of shop.keep_small at main.agni:"),
            ("a package interface is used and provided by the caller", InterfaceUser, true, "run", 0, "300 300\n250 250\n"),
            ("a library uses another package's types", OtherPackageCaller, true, "run", 0, "8 2 3\n"),
            ("another package's range rule holds through a library", OtherPackageCaller.Replace("middle.twice(4)", "middle.twice(0)", StringComparison.Ordinal), true, "check", 1, "The value 0 does not fit Qty"),
            ("a user record breaking a package interface promise is Broken", BrokenMug, true, "verify", 1, "Broken    main.Mug.price  ensures result >= 0 (from Priced)"),
            ("a far interface: a wrong user record is Broken", BrokenMug, true, "verify", 1, "Broken    main.Mug.price  ensures result >= 0 (from Priced)"),
            ("a far interface: a wrong user record is not all proved", BrokenMug, true, "verify --all-proved", 1, "Broken    main.Mug.price  ensures result >= 0 (from Priced)"),
            ("a far interface: a user record nobody calls gets a verdict", FarMeter, true, "verify --all-proved", 0, "Proved    main.Tap.turn  ensures n == old(n) (from Turned)"),
            ("a package function with a Proved ensures finishes", Caller, true, "verify --all-proved", 0, "Proved    main.answer  ensures result == 4"),
            ("a package function without a promise may not finish", "use package \"Shop\"\nfn f() -> Int { return shop.count(4) }\nfn g() -> Int { return f() }\nfn main() {}\n", false, "verify --all-proved", 1, "not sure  main.f  always finishes at main.agni, line 2, column 4 it calls shop.count, and its package does not show that it always finishes"),
            ("a far interface: a member without a promise may not finish", "use package \"Shop\"\nfn f(a: shop.Asked) -> Int { return a.ask(1) }\nfn main() {}\n", true, "verify --all-proved", 1, "not sure  main.f  always finishes at main.agni, line 2, column 4 it calls shop.Asked.ask, and its package does not show that it always finishes"),
            ("a far interface: a requires nobody calls does not count", "use package \"Shop\"\nfn main() {}\n", true, "verify --all-proved", 0, "0 of 0 promises proved"),
            ("a far interface: a requires that a call breaks is named", "use package \"Shop\"\nfn ask(a: shop.Asked) -> Int { return a.ask(-1) }\nfn main() {}\n", true, "verify --all-proved", 1, "not sure  shop.Asked.ask  requires n >= 0"),
            ("a user record breaking a package interface promise stops", BrokenMug, true, "run", 70, "main.Mug.price broke its promise ensures result >= 0 (from Priced)"),
            ("a user record may not add a requires to a package interface member", BrokenMug.Replace("fn price() -> Int {", "fn price() -> Int\n        requires size > 0\n    {", StringComparison.Ordinal), true, "check", 1, "AGNI3502"),
            ("a broken requires names the package function", Caller.Replace("keep(4)", "keep(-1)", StringComparison.Ordinal), true, "run", 70, "the caller broke the promise requires n >= 0 of shop.keep at main.agni:"),
            ("contracts name package types and count library promises", RangeCaller + "fn take(q: shop.Qty) -> Int {\n    return q\n}\n", true, "contracts", 0, "shop.Qty is from 1 to 10\n"),
            ("a package function that calls a visiting record counts as a visit", "use package \"Shop\"\n\nkeeper Counter {\n    var n: Int\n}\n\nrecord Provider: shop.Priced {\n    c: Counter\n\n    fn price() -> Int {\n        let k = c\n        return with k { k.n }\n    }\n}\n\nfn main() {\n    let c = Counter(n: 1)\n    let p = Provider(c: c)\n    print(\"{shop.cost(p)}\")\n    with c {\n        print(\"{shop.cost(p)}\")\n    }\n}\n", true, "check", 1, "AGNI3404"),
            ("a package value that hides a visiting record counts as a visit", "use package \"Shop\"\n\nkeeper Counter {\n    var n: Int\n}\n\nrecord Provider: shop.Priced {\n    c: Counter\n\n    fn price() -> Int {\n        let k = c\n        return with k { k.n }\n    }\n}\n\nfn main() {\n    let c = Counter(n: 1)\n    let hidden = shop.hide(Provider(c: c))\n    with c {\n        print(\"{hidden.label()}\")\n    }\n}\n", true, "check", 1, "AGNI3404"),
            ("a record that provides an interface is imported", InterfaceCaller, true, "run", 0, "3\n4\n"),
            ("a waiting package function gives a value, nothing, a list and a record", WaitCaller, false, "run", 0, "3 2 3 8\n"),
            ("a waiting package function runs inside a parallel block", WaitParallel, false, "run", 0, "5 4\n"),
            ("a waiting package function stops inside the library", WaitCaller.Replace("let a = await shop.later(3)", "let a = await shop.grow(3)", StringComparison.Ordinal), false, "run", 70, "Agni stopped the program"),
            ("a waiting package function stops when the caller breaks requires", WaitCallerBroken, false, "run", 70, "the caller broke the promise requires n >= 0 of shop.later at main.agni:"),
            ("a waiting package function with a broken requires is Broken", WaitCallerBroken, false, "verify", 1, "Broken    shop.later  requires n >= 0"),
            ("a waiting package function with a proved ensures proves the caller", WaitProved, true, "verify", 0, "Proved    main.answer  ensures result == 4"),
            ("a waiting package function without await is refused", WaitNoAwait, false, "check", 1, "await"),
            ("a waiting package function shows async in contracts", WaitProved, false, "verify", 0, "Proved    main.answer  ensures result == 4"),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async ct =>
            {
                using CliKit kit = CliKit.Open("library-caller");
                string source = row.Name switch
                {
                    _ when row.Name.StartsWith("a waiting package function", StringComparison.Ordinal) => WaitLibrary,
                    "re-verify a library with a failing call in a test" => Library
                        + "fn valid_call() -> Int { return keep(1) }\ntest \"requires\" { print(\"{keep(-1)}\") }\n",
                    "a package function without a promise may not finish" => Library
                        + new string('/', 2) + " Counts up to n.\npub fn count(n: Int) -> Int {\n    var i = 0\n    while i != n {\n        i = i + 1\n    }\n    return i\n}\n",
                    "package helper fits stay in the package" => RangeLibrary
                        + new string('/', 2) + " Returns the supplied count.\npub fn guarded(n: Int) -> Int\n    requires n >= 1 and n <= 10\n    ensures result == keep_qty(n)\n{ return n }\n",
                    "unproved ensures are ignored" or "an unproved package promise gives no limit" => Library.Replace("    return n\n", "    var total = 0\n    while total < n {\n        total = total + 1\n    }\n    return total\n", StringComparison.Ordinal),
                    "guarded record ensures are ignored" => RecordLibrary.Replace("return amount\n", "return raw()\n", StringComparison.Ordinal),
                    "an interface promise a package record leaves not sure is not assumed" or "an unproved interface promise is listed" => UnsureInterfaceLibrary,
                    "a direct record call cannot assume an unproved inherited promise" or "a direct record call lists an unproved inherited promise" => PublicUnsureInterfaceLibrary,
                    "a private provider returned by a public factory blocks interface proof"
                        or "a wrapper cannot publish an unproved dispatch assumption" => PrivateInterfaceLibrary,
                    "a package value that hides a visiting record counts as a visit" => HidingLibrary,
                    _ when row.Source.Contains("record Provider: shop.Priced", StringComparison.Ordinal) => CallbackLibrary,
                    _ when row.Name.StartsWith("a far interface", StringComparison.Ordinal) => FarInterfaceLibrary,
                    "a direct record call uses a proved inherited promise" => InterfaceLibrary.Replace("    fn price() -> Int\n        ensures result >= 0\n    {", "    pub fn price() -> Int {", StringComparison.Ordinal),
                    "a dependency interface uses its own Qty" => DependencyInterfaceLibrary,
                    "a dependency qualifier does not capture a parameter in another file" => RangeLibrary,
                    _ when row.Source.Contains("shop.Line(amount:", StringComparison.Ordinal) => RecordLibrary,
                    _ when row.Source is ThroughInterface or BrokenMug || row.Name.StartsWith("a user record", StringComparison.Ordinal) => InterfaceLibrary,
                    "a record that provides an interface is imported" or "a package interface is used and provided by the caller" => InterfaceLibrary,
                    "a library uses another package's types" or "another package's range rule holds through a library" => RangeLibrary,
                    _ => row.Source.Contains("shop.Qty", StringComparison.Ordinal) ? RangeLibrary : Library,
                };
                bool twoFile = row.Source.Contains("shop.line(", StringComparison.Ordinal);
                string? units = twoFile ? await kit.WriteAsync("units.agni", TwoFileUnits, ct).ConfigureAwait(false) : null;
                await PrepareAsync(kit, "1.0.0", twoFile ? TwoFileLibrary : source, ct).ConfigureAwait(false);
                if (units is not null)
                {
                    File.Delete(units);
                }

                if (row.ReplaceSource)
                {
                    ChangeSource(kit, "1.0.0", null);
                }

                if (row.Name == "older dotted DLL entries still run")
                {
                    UseDottedEntry(kit, "1.0.0");
                }

                if (row.Source.Contains("use package \"middle\"", StringComparison.Ordinal))
                {
                    if (row.Name == "a dependency qualifier does not capture a parameter in another file")
                    {
                        await kit.WriteAsync("cart.agni", DependencyCollisionCart.Replace("INTENT", new string('/', 2), StringComparison.Ordinal), ct).ConfigureAwait(false);
                    }

                    string middle = row.Name switch
                    {
                        "a dependency interface uses its own Qty" => DependencyInterfaceMiddle,
                        "a dependency qualifier does not capture a parameter in another file" => DependencyCollisionMiddle,
                        _ => OtherPackageMiddle,
                    };
                    await PackMiddleAsync(kit, middle, ct).ConfigureAwait(false);
                    await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\nShop = \"1.0.0\"\n", ct).ConfigureAwait(false);
                }

                if (row.Name == "a library uses another package's types")
                {
                    await kit.WriteAsync("agni.toml", "name = \"outer\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"An outer library.\"\n\n[packages]\nmiddle = \"1.0.0\"\n", ct).ConfigureAwait(false);
                    await kit.WriteAsync("outer.agni", "use package \"middle\"\n" + new string('/', 2)
                        + " Reads the order.\npub fn count(order: middle.Order) -> Int { return order.lines.length }\n", ct).ConfigureAwait(false);
                    await TestRows.RunAsync("pack imports a direct dependency with transitive field types", async token =>
                    {
                        ProcessResult outer = await kit.AgniAsync(token, "build", "outer.agni", "--pack").ConfigureAwait(false);
                        Check.Equal(0, outer.ExitCode, outer.Output + outer.Error);
                        string archive = Path.Combine(kit.Folder, "bin", "outer.1.0.0.nupkg");
                        LibraryPackageRead parsed = LibraryPackages.Read(archive);
                        Check.True(parsed.IsValid, string.Join("\n", parsed.Problems));
                        Check.SameItems(["Agni.Runtime", "middle"], parsed.Package!.Dependencies.Select(static d => d.Id));
                        File.Move(archive, Path.Combine(kit.Folder, "feed", Path.GetFileName(archive)));
                        await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nouter = \"1.0.0\"\nmiddle = \"1.0.0\"\nShop = \"1.0.0\"\n", token).ConfigureAwait(false);
                        string consumer = "use package \"outer\"\n" + row.Source.Replace("{order.lines.length}", "{outer.count(order)}", StringComparison.Ordinal);
                        await kit.WriteAsync("outer_buyer.agni", consumer, token).ConfigureAwait(false);
                        ProcessResult imported = await kit.AgniAsync(token, "run", "outer_buyer.agni").ConfigureAwait(false);
                        Check.Equal(0, imported.ExitCode, imported.Output + imported.Error);
                        Check.Equal("8 2 3\n", imported.Output);
                    }, ct).ConfigureAwait(false);
                }

                await kit.WriteAsync("main.agni", row.Source, ct).ConfigureAwait(false);
                string[] words = row.Command.Split(' ');
                ProcessResult result = await kit.AgniAsync(ct, [words[0], "main.agni", .. words[1..]]).ConfigureAwait(false);
                Check.Equal(row.Exit, result.ExitCode, result.Output + result.Error);
                if (row.Command == "verify --save")
                {
                    Check.Contains("verify failing input", await File.ReadAllTextAsync(Path.Combine(kit.Folder, "main.agni"), ct).ConfigureAwait(false));
                }

                if (row.Name == "re-verify a library with a failing call in a test")
                {
                    Check.DoesNotContain("AGNI3628", result.Output + result.Error);
                }

                if (row.Name == "package helper fits stay in the package")
                {
                    using JsonDocument json = JsonDocument.Parse(result.Output);
                    Check.Equal(0, json.RootElement.GetProperty("rangeFits").GetArrayLength(), row.Name);
                }
                else
                {
                    Check.Contains(string.Join(' ', row.Expected.Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)), string.Join(' ', (result.Output + result.Error).Split((char[])[' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries)));
                }

                Check.True(!(result.Output + result.Error).Contains("$package$", StringComparison.Ordinal), "no internal package names: " + result.Output + result.Error);
                if (row.Name == "a private provider returned by a public factory blocks interface proof")
                {
                    ProcessResult package = await kit.AgniAsync(ct, "contracts", Path.Combine("feed", "shop.1.0.0.nupkg"), "--json").ConfigureAwait(false);
                    Check.Equal(0, package.ExitCode, package.Error);
                    using JsonDocument view = JsonDocument.Parse(package.Output);
                    JsonElement promise = view.RootElement.GetProperty("contract").GetProperty("interfaces")[0]
                        .GetProperty("members")[0].GetProperty("promises")[0];
                    Check.Equal("Guarded", promise.GetProperty("verdict").GetString());
                }

                if (row.Name == "a waiting package function shows async in contracts")
                {
                    ProcessResult package = await kit.AgniAsync(ct, "contracts", Path.Combine("feed", "shop.1.0.0.nupkg")).ConfigureAwait(false);
                    Check.Equal(0, package.ExitCode, package.Output + package.Error);
                    Check.Contains("pub async fn later(n: Int) -> Int", package.Output);
                    Check.Contains("pub async fn pause()", package.Output);
                }

                if (row.Name is "an unproved interface promise is listed" or "a direct record call lists an unproved inherited promise")
                {
                    Check.Contains("Guarded library promises checked at run time:\n", result.Output);
                    Check.Contains("Taken on trust: 0 ", result.Output);
                    ProcessResult audit = await kit.AgniAsync(ct, "audit", "main.agni").ConfigureAwait(false);
                    Check.Equal(0, audit.ExitCode, audit.Output + audit.Error);
                    Check.Contains("Guarded library promises checked at run time:\n  " + row.Expected, audit.Output);
                    Check.DoesNotContain("Library promises taken on trust:", audit.Output);
                    Check.Contains("Taken on trust: 0.", audit.Output);

                    ProcessResult jsonAudit = await kit.AgniAsync(ct, "audit", "main.agni", "--json").ConfigureAwait(false);
                    Check.Equal(0, jsonAudit.ExitCode, jsonAudit.Output + jsonAudit.Error);
                    using JsonDocument view = JsonDocument.Parse(jsonAudit.Output);
                    JsonElement root = view.RootElement;
                    Check.True(!root.TryGetProperty("libraryAssumptions", out _), jsonAudit.Output);
                    Check.Equal(0, root.GetProperty("assumptionCount").GetInt32());
                    Check.Equal("Guarded", root.GetProperty("guardedLibraryPromises").EnumerateArray().Single().GetProperty("verdict").GetString());
                }
                else if (words[0] == "contracts" && row.Source != ThroughInterface)
                {
                    Check.Contains("Taken on trust: 1 (1 library promise).", result.Output);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test(TimeoutSeconds = 120)]
    private static async Task Audit_and_approval_track_library_promises(CancellationToken cancellationToken)
    {
        (string Name, string? Part, string Before, string After)[] rows =
        [
            ("audit and approval", null, "", ""),
            ("approve a Guarded package promise", null, "", ""),
            ("same count with changed package", null, "", ""),
            ("re-verify changed source", null, "", ""),
            ("re-verify missing external interface coverage", null, "", ""),
            ("re-verify an unchanged package record", "", "", ""),
            ("re-verify a changed parameter name", "ticket, signature", "ticket(n: Int)", "ticket(x: Int)"),
            ("re-verify a changed parameter type", "keep_qty, signature", "keep_qty(q: Qty)", "keep_qty(q: Int)"),
            ("re-verify a changed result type", "keep_qty, signature", "keep_qty(q: Qty) -> Qty", "keep_qty(q: Qty) -> Int"),
            ("re-verify a changed record field", "Ticket, type declaration", "amount: Int\"", "amount: Qty\""),
            ("re-verify a changed choice case", "Size, type declaration", "Large(amount: Int)", "Large(amount: Qty)"),
            ("re-verify a changed range declaration", "Qty, type declaration", "pub type Qty = Int where value >= 1", "pub type Qty = Int where value >= 2"),
            ("re-verify a changed type rule", "Qty, type rule", "\"text\": \"Int where value >= 1", "\"text\": \"Int where value >= 2"),
            ("re-verify a changed keeper rule", "Stock, keeper rule", "invariant on_hand >= 0", "invariant on_hand >= 1"),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async ct =>
            {
                using CliKit kit = CliKit.Open("library-assumptions");
                if (row.Part is { } part)
                {
                    await CheckPackageRecordAsync(kit, part, row.Before, row.After, ct).ConfigureAwait(false);
                    return;
                }

                if (row.Name == "re-verify missing external interface coverage")
                {
                    await CheckExternalCoverageAsync(kit, ct).ConfigureAwait(false);
                    return;
                }

                bool guarded = row.Name == "approve a Guarded package promise";
                await PrepareAsync(kit, "1.0.0", guarded ? UnsureInterfaceLibrary : Library, ct).ConfigureAwait(false);
                await kit.WriteAsync("main.agni", guarded ? ThroughInterface : Caller, ct).ConfigureAwait(false);
                if (row.Name == "re-verify changed source")
                {
                    await VerifyDependencyAsync(kit, ct).ConfigureAwait(false);
                    await PrepareAsync(kit, "1.1.0", Library, ct).ConfigureAwait(false);
                    ChangeSource(kit, "1.1.0", Library.Replace("return n", "return 0", StringComparison.Ordinal));
                    ProcessResult disagreed = await kit.AgniAsync(ct, "verify", "main.agni", "--libraries").ConfigureAwait(false);
                    Check.Equal(1, disagreed.ExitCode, disagreed.Output + disagreed.Error);
                    Check.Contains("AGNI3628", disagreed.Error);
                    Check.Contains("recorded Proved, re-verified Broken", disagreed.Error);
                    await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\nShop = \"1.1.0\"\n", ct).ConfigureAwait(false);
                    ProcessResult conflict = await kit.AgniAsync(ct, "check", "through_middle.agni").ConfigureAwait(false);
                    Check.Equal(2, conflict.ExitCode, conflict.Output + conflict.Error);
                    Check.Contains("AGNI3677", conflict.Error);
                    return;
                }

                ProcessResult approved = await kit.AgniAsync(ct, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
                if (guarded)
                {
                    string path = Path.Combine(kit.Folder, "main.baseline.json");
                    string baselineText = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
                    using JsonDocument baselineJson = JsonDocument.Parse(baselineText);
                    JsonElement root = baselineJson.RootElement;
                    JsonElement promise = root.GetProperty("libraryAssumptions").EnumerateArray().Single();
                    Check.Equal("Guarded", promise.GetProperty("verdict").GetString());
                    Check.Equal(1, root.GetProperty("assumptionCount").GetInt32());
                    ProcessResult accepted = await kit.AgniAsync(ct, "check", "main.agni").ConfigureAwait(false);
                    Check.Equal(0, accepted.ExitCode, accepted.Output + accepted.Error);

                    JsonNode previous = JsonNode.Parse(baselineText)!;
                    previous["libraryAssumptions"]![0]!["verdict"] = "Proved";
                    await File.WriteAllTextAsync(path, previous.ToJsonString(), ct).ConfigureAwait(false);
                    ProcessResult refused = await kit.AgniAsync(ct, "check", "main.agni").ConfigureAwait(false);
                    Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
                    Check.Contains("AGNI3629", refused.Error);
                    return;
                }

                if (row.Name == "same count with changed package")
                {
                    await PrepareAsync(kit, "1.1.0", Library.Replace("result == n", "result >= n", StringComparison.Ordinal), ct).ConfigureAwait(false);
                    ProcessResult refused = await kit.AgniAsync(ct, "build", "main.agni").ConfigureAwait(false);
                    Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
                    Check.Contains("AGNI3629", refused.Error);
                    ProcessResult waits = await kit.AgniAsync(ct, "audit", "main.agni").ConfigureAwait(false);
                    Check.Equal(1, waits.ExitCode, waits.Output + waits.Error);
                    Check.True(waits.Output.StartsWith("Library promises changed, and a person reviews them.\n", StringComparison.Ordinal), waits.Output + waits.Error);
                    ProcessResult changed = await kit.AgniAsync(ct, "contracts", "main.agni", "--approve").ConfigureAwait(false);
                    Check.Equal(0, changed.ExitCode, changed.Output + changed.Error);
                    Check.Contains("added library assumption: shop 1.1.0, keep, ensures result >= n (Proved)", changed.Output);
                    Check.Contains("removed library assumption: shop 1.0.0, keep, ensures result == n (Proved)", changed.Output);
                    return;
                }

                ProcessResult audit = await kit.AgniAsync(ct, "audit", "main.agni", "--json").ConfigureAwait(false);
                Check.Equal(0, audit.ExitCode, audit.Output + audit.Error);
                using JsonDocument json = JsonDocument.Parse(audit.Output);
                JsonElement assumption = json.RootElement.GetProperty("libraryAssumptions").EnumerateArray().Single();
                Check.Equal("shop", assumption.GetProperty("library").GetString());
                Check.Equal("1.0.0", assumption.GetProperty("version").GetString());
                Check.Equal("keep", assumption.GetProperty("function").GetString());
                Check.Equal("ensures result == n", assumption.GetProperty("promise").GetString());
                Check.Equal("Proved", assumption.GetProperty("verdict").GetString());
                string baseline = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "main.baseline.json"), ct).ConfigureAwait(false);
                using JsonDocument locked = JsonDocument.Parse(baseline);
                Check.Equal(1, locked.RootElement.GetProperty("assumptionCount").GetInt32());
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task CheckPackageRecordAsync(CliKit kit, string part, string before, string after, CancellationToken cancellationToken)
    {
        const string Keeper = """

            pub keeper Stock {
                var on_hand: Int

                invariant on_hand >= 0

                fn count() -> Int {
                    return on_hand
                }
            }

            """;
        await PrepareAsync(kit, "1.0.0", Library + RangeLibrary + Keeper, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Caller, cancellationToken).ConfigureAwait(false);
        if (part.Length != 0)
        {
            string archive = Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", "1.0.0"));
            LibraryPackageRead package = LibraryPackages.Read(archive);
            Check.True(package.IsValid, string.Join("\n", package.Problems));
            await EditContractAsync(archive, package, before, after, cancellationToken).ConfigureAwait(false);
        }

        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "main.agni", "--libraries").ConfigureAwait(false);
        const string CallerVerdict = "Proved    main.answer  ensures result == 4";
        if (part.Length == 0)
        {
            Check.Equal(0, result.ExitCode, result.Output + result.Error);
            Check.Contains(CallerVerdict, result.Output);
            return;
        }

        Check.Equal(1, result.ExitCode, result.Output + result.Error);
        Check.Contains($"AGNI3628: shop 1.0.0, {part}: recorded ", result.Error);
        Check.Contains(", re-verified ", result.Error);
        Check.DoesNotContain(CallerVerdict, result.Output);
    }

    private static async Task CheckExternalCoverageAsync(CliKit kit, CancellationToken cancellationToken)
    {
        const string Middle = """
            use package "Shop"

            record Cup: shop.Priced {
                cents: Int

                fn price() -> Int {
                    var total = 0
                    while total < cents and total < 1000 {
                        total = total + 1
                    }
                    return total
                }
            }

            INTENT Returns a cup.
            pub fn cup(cents: Int) -> shop.Priced { return Cup(cents: cents) }

            """;
        await PrepareAsync(kit, "1.0.0", InterfaceLibrary, cancellationToken).ConfigureAwait(false);
        string archive = await PackMiddleAsync(kit, Middle, cancellationToken).ConfigureAwait(false);
        LibraryPackageRead package = LibraryPackages.Read(archive);
        Check.True(package.IsValid, string.Join("\n", package.Problems));
        Check.Equal("shop.Priced", package.Package!.Contract.ExternalInterfaces!.Single());
        await EditContractAsync(archive, package, "\"shop.Priced\"", new string(' ', 13), cancellationToken).ConfigureAwait(false);

        LibraryPackageRead changed = LibraryPackages.Read(archive);
        Check.True(changed.IsValid, string.Join("\n", changed.Problems));
        Check.Equal(0, changed.Package!.Contract.ExternalInterfaces!.Count);
        await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\nShop = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        string caller = "use package \"middle\"\n" + ThroughInterface.Replace("shop.tea(2)", "middle.cup(2)", StringComparison.Ordinal);
        await kit.WriteAsync("main.agni", caller, cancellationToken).ConfigureAwait(false);
        ProcessResult refused = await kit.AgniAsync(cancellationToken, "verify", "main.agni", "--libraries").ConfigureAwait(false);
        Check.Equal(1, refused.ExitCode, refused.Output + refused.Error);
        Check.Contains("AGNI3628: middle 1.0.0, externalInterfaces: recorded [], re-verified [shop.Priced].", refused.Error);
        Check.DoesNotContain("Proved    main.f", refused.Output);
    }

    private static async Task EditContractAsync(string archive, LibraryPackageRead read, string before, string after, CancellationToken cancellationToken)
    {
        LibraryPackage package = read.Package!;
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        string path = LibraryPackages.LibraryPath(package.Id, package.Target);
        ZipArchiveEntry entry = zip.GetEntry(path)!;
        using var buffer = new MemoryStream();
        using (Stream original = entry.Open())
        {
            await original.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        byte[] dll = buffer.ToArray();
        byte[] oldBytes = Encoding.UTF8.GetBytes(before);
        byte[] newBytes = Encoding.UTF8.GetBytes(after);
        Check.Equal(oldBytes.Length, newBytes.Length);
        int resource = dll.AsSpan().IndexOf(read.StoredContract.Span);
        int offset = read.StoredContract.Span.IndexOf(oldBytes);
        Check.True(resource >= 0 && offset >= 0, "the DLL embeds the field to edit: " + before);
        newBytes.CopyTo(dll.AsSpan(resource + offset));
        entry.Delete();
        using Stream replaced = zip.CreateEntry(path).Open();
        await replaced.WriteAsync(dll, cancellationToken).ConfigureAwait(false);
    }

    private static async Task VerifyDependencyAsync(CliKit kit, CancellationToken cancellationToken)
    {
        const string Middle = """
            use package "Shop"

            INTENT Keeps a nonnegative quantity.
            pub fn keep(n: Int) -> Int
                requires n >= 0
                ensures result == n
            {
                return shop.keep(n)
            }

            """;
        string archive = await PackMiddleAsync(kit, Middle, cancellationToken).ConfigureAwait(false);
        LibraryPackageRead package = LibraryPackages.Read(archive);
        Check.True(package.IsValid, string.Join("\n", package.Problems));
        Check.Equal("[1.0.0]", package.Package!.Dependencies.Single(d => d.Id == "Shop").Version);
        await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nmiddle = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        string throughMiddle = Caller.Replace("Shop", "middle", StringComparison.Ordinal).Replace("shop.keep", "middle.keep", StringComparison.Ordinal);
        await kit.WriteAsync("through_middle.agni", throughMiddle, cancellationToken).ConfigureAwait(false);
        ProcessResult agreement = await kit.AgniAsync(cancellationToken, "verify", "through_middle.agni", "--libraries").ConfigureAwait(false);
        Check.Equal(0, agreement.ExitCode, agreement.Output + agreement.Error);
        Check.Contains("Proved    through_middle.answer  ensures result == 4", agreement.Output);
    }

    private static async Task<string> PackMiddleAsync(CliKit kit, string source, CancellationToken cancellationToken)
    {
        await kit.WriteAsync("agni.toml", "name = \"middle\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n\n[packages]\nShop = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("middle.agni", source.Replace("INTENT", new string('/', 2), StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult packed = await kit.AgniAsync(cancellationToken, "build", "middle.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
        string archive = Path.Combine(kit.Folder, "feed", "middle.1.0.0.nupkg");
        File.Move(Path.Combine(kit.Folder, "bin", "middle.1.0.0.nupkg"), archive);
        return archive;
    }

    internal static async Task PrepareAsync(CliKit kit, string version, string source, CancellationToken cancellationToken)
    {
        string feed = Path.Combine(kit.Folder, "feed");
        Directory.CreateDirectory(feed);
        string config = $"""
            <configuration>
              <config><add key="globalPackagesFolder" value="cache" /></config>
              <packageSources><clear /><add key="local" value="{feed}" /></packageSources>
            </configuration>
            """;
        await kit.WriteAsync("nuget.config", config, cancellationToken).ConfigureAwait(false);
        var runtime = typeof(Agni.Runtime.SourceLocation).Assembly;
        string runtimeVersion = runtime.GetName().Version!.ToString(3);
        ImmutableArray<byte> runtimeBytes = [.. await File.ReadAllBytesAsync(runtime.Location, cancellationToken).ConfigureAwait(false)];
        byte[] package = LibraryPackages.Write(new LibraryPackageContent("Agni.Runtime", runtimeVersion, "net11.0", [], runtimeBytes, [], []));
        await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName("Agni.Runtime", runtimeVersion)), package, cancellationToken).ConfigureAwait(false);

        await kit.WriteAsync("agni.toml", $"name = \"shop\"\nversion = \"{version}\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n", cancellationToken).ConfigureAwait(false);
        string path = await kit.WriteAsync("shop.agni", source, cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, built.Output + built.Error);
        string file = LibraryPackages.FileName("shop", version);
        File.Move(Path.Combine(kit.Folder, "bin", file), Path.Combine(feed, file));
        File.Delete(path);
        await kit.WriteAsync("agni.toml", $"name = \"buyer\"\n\n[packages]\nShop = \"{version}\"\n", cancellationToken).ConfigureAwait(false);
    }

    private static void UseDottedEntry(CliKit kit, string version)
    {
        string archive = Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", version));
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        const string Dll = "lib/net11.0/shop.dll";
        ZipArchiveEntry entry = zip.GetEntry(Dll)!;
        using var image = new MemoryStream();
        using (Stream input = entry.Open())
        {
            input.CopyTo(image);
        }

        image.Position = 0;
        using var pe = new PEReader(image);
        MetadataReader metadata = pe.GetMetadataReader();
        StringHandle name = metadata.MethodDefinitions.Select(metadata.GetMethodDefinition)
            .Single(method => metadata.StringComparer.Equals(method.Name, "Line_total")).Name;
        int offset = pe.PEHeaders.MetadataStartOffset + metadata.GetHeapMetadataOffset(HeapIndex.String)
            + MetadataTokens.GetHeapOffset(name);
        byte[] bytes = image.ToArray();
        bytes[offset + "Line".Length] = (byte)'.';
        entry.Delete();
        using Stream output = zip.CreateEntry(Dll).Open();
        output.Write(bytes);
    }

    internal static void ChangeSource(CliKit kit, string version, string? source)
    {
        string archive = Path.Combine(kit.Folder, "feed", LibraryPackages.FileName("shop", version));
        using ZipArchive zip = ZipFile.Open(archive, ZipArchiveMode.Update);
        zip.GetEntry("agni/source/shop.agni")!.Delete();
        if (source is not null)
        {
            using Stream output = zip.CreateEntry("agni/source/shop.agni").Open();
            output.Write(Encoding.UTF8.GetBytes(source));
        }
    }
}
