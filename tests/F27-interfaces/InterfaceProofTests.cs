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
