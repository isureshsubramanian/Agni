using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.TestRunner;
using Agni.Tests.Bounded;
using Agni.Tests.Contracts;
using Agni.Tests.Functions;

namespace Agni.Tests.Sequences;

internal static class SequenceProofTests
{
    [Test]
    private static Task Sequence_checks(CancellationToken cancellationToken) => CaseRows.RunAsync(
    [
        ("checked arithmetic across yields", token => Proves("""
            fn items(n: Int) -> Seq<Int>
                requires n >= 1 and n <= 10
            {
                yield n + 1
                yield 20 / n
            }
            """, [ObligationKind.Overflow, ObligationKind.DivisorNotZero], token)),
        ("list index inside yield", token => Proves("""
            fn items(xs: List<Int>) -> Seq<Int>
                requires xs.length > 0
            {
                yield xs[0]
            }
            """, [ObligationKind.ListInRange], token)),
        ("counterexample runs the producer beyond its first yield", async token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn items() -> Seq<Int> {
                    let xs = [1]
                    yield xs[0]
                    yield xs[1]
                }
                """);
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, token).ConfigureAwait(false);
            Check.Equal(1, report.Overflows.Count(check => check.IsBroken), "second index is Broken");
        }),
        ("ordinary invariant inside a producer", token => Proves("""
            fn items() -> Seq<Int> {
                var n = 0
                while n < 2
                    invariant n >= 0 and n <= 2
                {
                    yield n
                    n += 1
                }
            }
            """, [ObligationKind.InvariantStart, ObligationKind.InvariantKept], token)),
        ("range item gives only its type rules", token => Proves("""
            type Positive = Int where value >= 1 and value <= 20
            fn consume(items: Seq<Positive>) {
                for n in items {
                    let _ = 10 / n
                }
            }
            """, [ObligationKind.DivisorNotZero, ObligationKind.Overflow], token)),
        ("sequence invariant is preserved on continue", token => Proves("""
            fn consume(items: Seq<Int>) {
                var n = 0
                for x in items
                    invariant n == 0
                {
                    if x == 0 { continue }
                    n = 0
                }
            }
            """, [ObligationKind.InvariantStart, ObligationKind.InvariantKept], token)),
        ("a broken sequence invariant is reported after a continue", async token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn items() -> Seq<Int> { yield 1 }
                fn consume() {
                    var n = 0
                    for _ in items()
                        invariant n == 0
                    {
                        n = 1
                        continue
                    }
                }
                """);
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, token).ConfigureAwait(false);
            LoopVerdict invariant = report.Loops.Single();
            Check.True(invariant.IsBroken, invariant.Reason);
            Check.Equal(LoopFailure.Kept, invariant.Failure, "the first invariant check succeeds");
        }),
        ("items can differ and an empty sequence is possible", token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn items() -> Seq<Int> { yield 1 }
                fn consume() {
                    var last = 0
                    for x in items() {
                        assert x == 1
                        last = x
                    }
                    assert last == 1
                }
                """);
            VerificationReport report = Verifier.Verify(program, token);
            Check.Equal(2, report.Asserts.Count, "both asserts are checked");
            Check.True(report.Asserts.All(check => !check.Proved), "the loop cannot assume a particular item or a first iteration");
            return Task.CompletedTask;
        }),
        ("requires is checked even if nobody enumerates", async token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn items(n: Int) -> Seq<Int>
                    requires n > 0
                { yield n }
                fn wrong() { let _ = items(0) }
                """);
            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, token).ConfigureAwait(false);
            Check.True(report.Promises.Single(promise => promise.Promise.Kind == CorePromiseKind.Requires).IsBroken, "requires breaks at the call");
        }),
        ("bounded rounds include zero and give each item a fresh value", token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn consume(items: Seq<Int>) {
                    var rounds = 0
                    var last = 0
                    for x in items {
                        if rounds == 1 { assert last == x }
                        last = x
                        rounds += 1
                    }
                    assert rounds <= 2
                    assert rounds > 0
                }
                """);
            BoundedRun run = BoundedVerifier.Verify(program, 2, token);
            Check.True(run.Functions["consume"].LoopsCut, "another round remains possible");
            BoundedKit.AssertIsProved(run.Report, "consume", "rounds <= 2");
            BoundedKit.AssertNotBounded(run.Report, "consume", "rounds > 0");
            BoundedKit.AssertNotBounded(run.Report, "consume", "last == x");
            return Task.CompletedTask;
        }),
        ("generated tests and counterexamples skip sequence inputs", async token =>
        {
            CoreProgram program = CoreKit.Lower("""
                fn consume(items: Seq<Int>, n: Int) -> Int
                    ensures result == 0
                { return n }
                """);
            GeneratedReport generated = await GeneratedTests.RunAsync(program, new GeneratedTestOptions(), null, token).ConfigureAwait(false);
            GeneratedFunctionReport skipped = generated.Functions.Single();
            Check.Equal(GeneratedOutcome.NotTested, skipped.Outcome, "generated outcome");
            Check.Equal("cannot generate a sequence input", skipped.Reason, "generated reason");
            VerificationReport verified = await Counterexamples.VerifyAsync(program, runMain: false, token).ConfigureAwait(false);
            Check.Contains(skipped.Reason, verified.Promises.Single().Reason);
        }),
        ("a promise of a function that reads a sequence names the sequence, not a while loop", token =>
        {
            VerificationReport report = Verifier.Verify(CoreKit.Lower("""
                fn first_n(source: Seq<Int>, count: Int) -> List<Int>
                    requires count >= 0
                    ensures result.length <= count
                {
                    var taken: List<Int> = []
                    for n in source
                        invariant taken.length <= count
                    {
                        if taken.length >= count {
                            break
                        }
                        mut taken.push(n)
                    }
                    return taken
                }
                """), token);
            PromiseVerdict promise = report.Promises.Single(p => p.Promise.Text == "ensures result.length <= count");
            Check.True(!promise.Proved, "a sequence may never end");
            Check.Contains("it reads a sequence, and a sequence may never end", promise.Reason);
            Check.DoesNotContain("while loop", promise.Reason);
            return Task.CompletedTask;
        }),
        ("sheet shows the sequence return type and reading", _ =>
        {
            var function = ContractsKit.CheckedSheet("fn items() -> Seq<Int> { yield 1 }").Functions.Single();
            Check.Contains("-> Seq<Int>", function.Header);
            Check.Contains("gives the items one at a time", function.Reading);
            return Task.CompletedTask;
        }),
    ], cancellationToken);

    private static Task Proves(string source, ObligationKind[] kinds, CancellationToken cancellationToken)
    {
        VerificationReport report = Verifier.Verify(CoreKit.Lower(source), cancellationToken);
        foreach (ObligationKind kind in kinds)
        {
            ObligationResult[] checks = [.. report.Results.Where(check => check.Obligation.Kind == kind)];
            Check.True(checks.Length > 0, $"found checks for {kind}");
            foreach (ObligationResult check in checks)
            {
                Check.True(check.Proved, $"{kind}: {check.Reason}");
            }
        }

        return Task.CompletedTask;
    }
}
