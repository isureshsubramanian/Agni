using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Functions;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Interfaces;

internal static class InterfaceProofTests
{
    private const string Meter = """
        interface Meter {
            fn read(n: Int) -> Int
                requires n >= 0
                ensures result >= n
        }

        """;

    private const string Providers = """
        interface Reading { fn read() -> Int }
        record Zero: Reading { fn read() -> Int { return 0 } }
        record One: Reading { fn read() -> Int { return 1 } }
        record Box<T>: Reading {
            item: T
            fn read() -> Int { return 0 }
        }

        """;

    private const string Eater = """
        interface Eater {
            fn eat(owned n: Int, mut m: Int)
                ensures n == 0
                ensures m == 2
        }

        """;

    private const string Circle = """
        interface Go {
            fn go(other: Go, n: Int) -> Int
                ensures result == n + 1 and result == n + 2
        }
        record Loopy: Go {
            fn go(other: Go, n: Int) -> Int { return help(other, n) }
        }
        fn help(g: Go, n: Int) -> Int
            ensures result == n + 1 and result == n + 2
        { return g.go(g, n) }
        fn start(g: Go, n: Int) -> Int
            ensures result == n + 1 and result == n + 2
        { return g.go(g, n) }
        lemma absurd(g: Go, n: Int)
            ensures n == n + 1
        { let r = start(g, n) }
        fn five() -> Int
            ensures result == 6
        {
            absurd(Loopy, 3)
            return 5
        }
        """;

    private const string Measured = """
        interface Sized {
            fn size(n: Int) -> Int
                ensures result == n
        }
        record Ruler: Sized { fn size(n: Int) -> Int { return n } }
        fn down(r: Ruler, n: Int) -> Int
            requires n >= 0 and n <= 100
            ensures result == 0
            decreases r.size(n)
        {
            if n == 0 { return 0 }
            return down(r, n - 1)
        }
        """;

    private const string MeasuredWithRequires = """
        interface Sized {
            fn size(n: Int) -> Int
                requires n >= 0
        }
        record Ruler: Sized {
            fn size(n: Int) -> Int
                ensures result >= 0
                ensures result <= n
            { return n }
        }
        fn down(r: Ruler, n: Int) -> Int
            ensures result == 0
            decreases r.size(-5)
        { return down(r, n) }
        """;

    private const string OnlyThroughInterface = """
        interface Go { fn go(n: Int) -> Int }
        record Back: Go { fn go(n: Int) -> Int { return down(Back, n - 1) } }
        fn down(g: Go, n: Int) -> Int
            requires n >= 0
            ensures result == 0
            decreases n
        {
            if n == 0 { return 0 }
            return g.go(n)
        }
        """;

    private static void Shrinks(string source, bool proved, string reason, CancellationToken cancellationToken)
    {
        VerificationReport report = Verify(source, cancellationToken);
        LoopVerdict line = report.Loops.Single(static l => l.Function == "down");
        Check.Equal(proved, line.Proved, line.Reason);
        Check.Equal(proved, report.Promises.Single(static p => p.Function == "down" && p.Promise.Kind == CorePromiseKind.Ensures).Proved, line.Reason);
        Check.Contains(reason, line.Reason);
    }

    [Test(Smoke = true)]
    private static Task Interface_calls_use_the_declared_promises(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("generic receiver", token => Proves(Meter + """
            fn read_it<T: Meter>(m: T, n: Int) -> Int
                requires n >= 0
                ensures result >= n
            { return m.read(n) }
            """, "read_it", "ensures result >= n", token)),
        ("interface receiver", token => Proves(Meter + """
            fn read_it(m: Meter, n: Int) -> Int
                requires n >= 0
                ensures result >= n
            { return m.read(n) }
            """, "read_it", "ensures result >= n", token)),
        ("generic total", token => Proves(InterfaceSamples.Read("I1") + InterfaceSamples.Read("I3"), "total_area", "ensures result >= 0.0", token)),
        ("mixed total", token => Proves(InterfaceSamples.Read("I1") + InterfaceSamples.Read("I4"), "total_mixed", "ensures result >= 0.0", token)),
        ("entry values in an interface promise", token => Proves("""
            interface Stepper {
                fn step(mut n: Int)
                    ensures n == old(n)
            }
            fn check(s: Stepper, mut n: Int)
                ensures n == old(n)
            { s.step(mut n) }
            """, "check", "ensures n == old(n)", token)),
        ("concrete caller sees inherited guarantees", token => Proves(Meter + """
            record Gauge: Meter { fn read(n: Int) -> Int { return n } }
            fn read_it(n: Int) -> Int
                requires n >= 0
                ensures result >= n
            { return Gauge.read(n) }
            """, "read_it", "ensures result >= n", token)),
        ("the record can prove both guarantees", token =>
        {
            VerificationReport report = Verify(Meter + """
                record Gauge: Meter {
                    fn read(n: Int) -> Int
                        ensures result == n
                    { return n }
                }
                """, token);
            IsProved(report, "Gauge.read", "ensures result >= n (from Meter)");
            IsProved(report, "Gauge.read", "ensures result == n");
            return Task.CompletedTask;
        }),
        ("hidden interface text cannot prove an incorrect literal", token =>
        {
            VerificationReport report = Verify("""
                keeper K { var n: Int }
                interface Face {}
                record Live: Face { k: K }
                fn describe() -> Text
                    ensures result == "Live(k: K(n: 42))"
                {
                    let item: Face = Live(k: K(n: 42))
                    return "{item}"
                }
                """, token);
            PromiseVerdict verdict = Promise(report, "describe", "ensures result == \"Live(k: K(n: 42))\"");
            Check.True(!verdict.Proved, verdict.Reason);
            return Task.CompletedTask;
        }),
        ("a limited comparison used as an explicit hypothesis", token => Proves("""
            fn choose<T: Ordered>(a: T, b: T) -> Bool
                requires a <= b
                ensures result
            { return true }
            """, "choose", "ensures result", token)),
    ], cancellationToken);

    [Test]
    private static Task Implementations_are_checked_with_their_inherited_promises(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("broken inherited guarantee", token => Broken(Meter + """
            record Gauge: Meter { fn read(n: Int) -> Int { return -1 } }
            """, "Gauge.read", "ensures result >= n (from Meter)", "n = 0", token)),
        ("NaN in a record field", token => Broken(InterfaceSamples.Read("I1"), "Circle.area", "ensures result >= 0.0 (from Shape)", "NaN", token)),
        ("I2 proves inherited and added guarantees", token =>
        {
            VerificationReport report = Verify(InterfaceSamples.Read("I1") + InterfaceSamples.Read("I2"), token);
            IsProved(report, "Square.area", "ensures result >= 0.0 (from Shape)");
            IsProved(report, "Square.area", "ensures result == 0.0 or result == side * side");
            return Task.CompletedTask;
        }),
        ("I5 cannot prove an unconditional maximum", token =>
        {
            PromiseVerdict verdict = Promise(Verify(InterfaceSamples.Read("I5"), token),
                "largest", "ensures forall x in xs: x <= result");
            Check.True(!verdict.Proved, verdict.Reason);
            return Task.CompletedTask;
        }),
        ("an interface caller cannot use a record's stronger result", token => Unsure(Meter + """
            record Gauge: Meter {
                fn read(n: Int) -> Int
                    ensures result == n
                { return n }
            }
            fn read_it(m: Meter, n: Int) -> Int
                requires n >= 0
                ensures result == n
            { return m.read(n) }
            """, "read_it", "ensures result == n", "could not rule out", token)),
        ("a non-finishing implementation is reported on its own", token =>
        {
            VerificationReport report = Verify("""
                interface Meter {
                    fn read() -> Int
                        ensures result >= 0
                }
                record Waiting: Meter {
                    fn read() -> Int {
                        var again = true
                        while again {}
                        return 0
                    }
                }
                fn read_it(m: Meter) -> Int
                    ensures result >= 0
                { return m.read() }
                """, token);
            NotSure(report, "Waiting.read", "ensures result >= 0 (from Meter)", "always finishes");
            IsProved(report, "read_it", "ensures result >= 0");
            return Task.CompletedTask;
        }),
        ("requirement is checked at dispatch", token => Broken(Meter + """
            record Gauge: Meter { fn read(n: Int) -> Int { return n } }
            fn read_it(m: Meter) -> Int { return m.read(-1) }
            """, "Gauge.read", "requires n >= 0 (from Meter)", "m = Gauge", token)),
        ("an unproved earlier guarantee cannot prove another", token => Unsure("""
            interface Reading {
                fn read() -> Int
                    ensures result > 0
                    ensures result >= 0
            }
            record ReadingBox: Reading { fn read() -> Int { return -1 } }
            """, "ReadingBox.read", "ensures result >= 0 (from Reading)", "relies on", token)),
        ("arithmetic in an inherited line is checked", token => Unsure("""
            interface Reading {
                fn read(n: Int) -> Int
                    ensures result == n + 1 or result == n
            }
            record ReadingBox: Reading { fn read(n: Int) -> Int { return n } }
            """, "ReadingBox.read", "ensures result == n + 1 or result == n (from Reading)", "overflow", token)),
        ("a second interface does not strengthen dispatch requirements", token => Unsure("""
            interface Positive {
                fn read(n: Int) -> Int
                    requires n >= 0
                    ensures result >= 0
            }
            interface Any { fn read(n: Int) -> Int }
            record Gauge: Positive, Any { fn read(n: Int) -> Int { return n } }
            """, "Gauge.read", "ensures result >= 0 (from Positive)", "could not rule out", token)),
        ("an owned value stays the same for the caller", token => Unsure(Eater + """
            fn feed(e: Eater, k: Int) -> Int
                ensures result == 0
            {
                var m = k
                var b = 1
                e.eat(owned m, mut b)
                return k
            }
            """, "feed", "ensures result == 0", "could not rule out", token)),
        ("an owned value stays the same for a generic caller", token => Unsure(Eater + """
            fn feed<T: Eater>(e: T, k: Int) -> Int
                ensures result == 0
            {
                var m = k
                var b = 1
                e.eat(owned m, mut b)
                return k
            }
            """, "feed", "ensures result == 0", "could not rule out", token)),
        ("a mut value still takes the promised value", token => Proves(Eater + """
            fn feed(e: Eater, k: Int) -> Int
                ensures result == 2
            {
                var m = k
                var b = 1
                e.eat(owned m, mut b)
                return b
            }
            """, "feed", "ensures result == 2", token)),
        ("a record that calls itself through its interface", token =>
        {
            VerificationReport report = Verify(Circle, token);
            NotSure(report, "Loopy.go", "ensures result == n + 1 and result == n + 2 (from Go)", "it may call itself through an interface");
            NotSure(report, "help", "ensures result == n + 1 and result == n + 2", "it may call itself through an interface");
            NotSure(report, "start", "ensures result == n + 1 and result == n + 2", "calls a function that may not finish (");
            NotSure(report, "absurd", "ensures n == n + 1", "may not finish");
            NotSure(report, "five", "ensures result == 6", "relies on");
            return Task.CompletedTask;
        }),
        ("a decreases line uses an inherited promise that is Proved", token =>
        {
            Shrinks(Measured, true, string.Empty, token);
            Shrinks(Measured.Replace("Int { return n }", "Int { return 100 - n }", StringComparison.Ordinal), false, "trusts a promise only when it is Proved", token);
            Shrinks(MeasuredWithRequires, false, "does not shrink", token);
            return Task.CompletedTask;
        }),
        ("a promise that calls with a value the interface forbids is not Proved", token =>
        {
            foreach ((string claim, bool proved) in (ValueTuple<string, bool>[])
            [
                ("r.size(-5) == 99", false),
                ("r.size(-5) == r.size(-5)", false),
                ("n >= 0 or r.size(n) == 99", false),
                ("r.size(5) <= 5", true),
                ("n < 0 or r.size(n) <= n", true),
            ])
            {
                VerificationReport report = Verify(MeasuredWithRequires + "\nfn f(r: Ruler, n: Int) -> Int\n    ensures " + claim + "\n{ return 1 }\n", token);
                Check.Equal(proved, Promise(report, "f", "ensures " + claim).Proved, claim);
            }

            return Task.CompletedTask;
        }),
        ("a decreases line in a circle through an interface says so", token =>
        {
            Shrinks(OnlyThroughInterface, false, "it may call itself through an interface", token);
            Shrinks(OnlyThroughInterface.Replace("return g.go(n)", "let _ = g.go(n)\n    return down(g, n - 1)", StringComparison.Ordinal), false, "it may call itself through an interface", token);
            return Task.CompletedTask;
        }),
        ("following calls to a bound does not finish the circle", token =>
        {
            CoreProgram program = CoreKit.Lower(Circle, "interface-circle.agni");
            VerificationReport merged = BoundedVerifier.Merge(program, Verifier.Verify(program, token), BoundedVerifier.Verify(program, 2, token));
            Check.Equal(0, merged.Promises.Count(static p => p.Proved), "no promise in the circle is proved");
            return Task.CompletedTask;
        }),
        ("a lemma does not trust a caller of a wrong provider", token =>
        {
            VerificationReport report = Verify(Circle.Replace("return help(other, n)", "return n", StringComparison.Ordinal), token);
            NotSure(report, "absurd", "ensures n == n + 1", "it calls Loopy.go");
            NotSure(report, "five", "ensures result == 6", "relies on");
            return Task.CompletedTask;
        }),
    ], cancellationToken);

    [Test]
    private static Task Interface_counterexamples_and_generated_inputs(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("replay reaches a second provider", token => Broken(Providers + """
            fn read_it(r: Reading) -> Int
                ensures result == 0
            { return r.read() }
            """, "read_it", "ensures result == 0", "r = One", token)),
        ("replay for a limited parameter", token => Broken(Providers + """
            fn read_it<T: Reading>(r: T) -> Int
                ensures result == 0
            { return r.read() }
            """, "read_it", "ensures result == 0", "r = One", token)),
        ("replay for Ordered", token => Broken("""
            fn check<T: Ordered>(a: T, b: T) -> Bool
                ensures result
            { return a < b }
            """, "check", "ensures result", "a = 0, b = 0", token)),
        ("generation tries another provider for a limited type", token => Generated(Providers + """
            fn read_it<T: Reading>(r: T) -> Int
                ensures result == 0
            { return r.read() }
            """, "read_it", GeneratedOutcome.Broken, "One", token)),
        ("generation supplies a valid Ordered example", token => Generated("""
            fn check<T: Ordered>(a: T) -> Bool
                ensures result
            { return a <= a }
            """, "check", GeneratedOutcome.Tested, null, token)),
    ], cancellationToken);

    private static Task Proves(string source, string function, string promise, CancellationToken cancellationToken)
    {
        IsProved(Verify(source, cancellationToken), function, promise);
        return Task.CompletedTask;
    }

    private static Task Unsure(string source, string function, string promise, string reason, CancellationToken cancellationToken)
    {
        NotSure(Verify(source, cancellationToken), function, promise, reason);
        return Task.CompletedTask;
    }

    private static async Task Broken(string source, string function, string promise, string input, CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(source, "interface-proof.agni");
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, cancellationToken).ConfigureAwait(false);
        PromiseVerdict verdict = Promise(report, function, promise);
        Check.True(verdict.IsBroken, verdict.Reason);
        Check.Contains(input, verdict.Counterexample!.Shown);
    }

    private static async Task Generated(string source, string function, GeneratedOutcome expected, string? input, CancellationToken cancellationToken)
    {
        CoreProgram program = CoreKit.Lower(source, "interface-generation.agni");
        GeneratedReport report = await GeneratedTests.RunAsync(program, new GeneratedTestOptions { Inputs = 8 },
            starting: null, cancellationToken).ConfigureAwait(false);
        GeneratedFunctionReport verdict = report.Functions.Single(row => row.Name == function);
        Check.Equal(expected, verdict.Outcome, verdict.Reason);
        if (input is not null)
        {
            Check.Equal(input, verdict.FailingInput.Single().Text);
        }
    }
}
