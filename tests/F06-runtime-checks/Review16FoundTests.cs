using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.RuntimeChecks;

internal static class Review16FoundTests
{
    private const string SetAddBesideRecordAdd = """
        record Bag {
            n: Int

            mut fn add(k: Int) {
                n += k
            }
        }

        fn main() {
            var s = Set([1, 2])
            mut s.add(3)
            var b = Bag(n: 0)
            mut b.add(5)
            print("{s} {b}")
        }
        """;

    private const string SetRemoveBesideRecordRemove = """
        record Bag {
            n: Int

            mut fn remove(k: Int) {
                n -= k
            }
        }

        fn main() {
            var s = Set([1, 2])
            mut s.remove(1)
            print("{s}")
        }
        """;

    [Test(FullGate = true)]
    private static Task Set_members_resolve_with_same_named_record_members(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("set add beside record add", Set_add_works_when_a_record_in_the_file_has_its_own_add),
                ("set remove beside record remove", Set_remove_works_when_a_record_in_the_file_has_its_own_remove),
            ],
            cancellationToken);

    private static async Task Set_add_works_when_a_record_in_the_file_has_its_own_add(CancellationToken cancellationToken)
    {
        await SameBothWaysAsync("review16-set-add", SetAddBesideRecordAdd, "Set([1, 2, 3]) Bag(n: 5)\n", cancellationToken).ConfigureAwait(false);
    }

    private static async Task Set_remove_works_when_a_record_in_the_file_has_its_own_remove(CancellationToken cancellationToken)
    {
        await SameBothWaysAsync("review16-set-remove", SetRemoveBesideRecordRemove, "Set([2])\n", cancellationToken).ConfigureAwait(false);
    }

    [Test(FullGate = true)]
    private static Task Set_and_bit_sum_build_timings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("two sets and 30 bit sums", Building_a_short_program_with_two_sets_and_bit_sums_finishes_within_forty_seconds),
                ("two sets and 60 bit sums", Building_sixty_bit_sums_beside_two_sets_takes_a_few_seconds),
            ],
            cancellationToken);

    private static async Task Building_a_short_program_with_two_sets_and_bit_sums_finishes_within_forty_seconds(CancellationToken cancellationToken)
    {
        var lines = new List<string>
        {
            "fn main() {",
            "    let a = [1, 2].length",
            "    let b = [1, 2, 3].length",
            "    let s = Set([a, b])",
            "    let t = Set([b, a])",
            "    print(\"{s} {t}\")",
        };
        for (int k = 0; k < 30; k++)
        {
            lines.Add("    print(\"{(" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + " & a) + ~b}\")");
        }

        lines.Add("}");
        string source = string.Join("\n", lines) + "\n";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(40));
        using CodeGenKit kit = CodeGenKit.Open("review16-slow-build");
        bool finished;
        try
        {
            CompileResult result = await kit.CompileAsync(source, "slow.agni", limit.Token).ConfigureAwait(false);
            finished = result.Succeeded;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            finished = false;
        }

        Check.True(finished, "a 37-line program should build well within forty seconds; proving which checks to drop took longer");
    }

    private static async Task Building_sixty_bit_sums_beside_two_sets_takes_a_few_seconds(CancellationToken cancellationToken)
    {
        var lines = new List<string>
        {
            "fn main() {",
            "    let a = [1, 2].length",
            "    let b = [1, 2, 3].length",
            "    let s = Set([a, b])",
            "    let t = Set([b, a])",
            "    print(\"{s} {t}\")",
        };
        for (int k = 0; k < 60; k++)
        {
            lines.Add("    print(\"{(" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + " & a) + ~b}\")");
        }

        lines.Add("}");
        string source = string.Join("\n", lines) + "\n";

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        using CodeGenKit kit = CodeGenKit.Open("review16-sixty-bit-sums");
        bool finished;
        try
        {
            CompileResult result = await kit.CompileAsync(source, "sixty.agni", limit.Token).ConfigureAwait(false);
            finished = result.Succeeded;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            finished = false;
        }

        Check.True(finished, "a 67-line program should build within ten seconds; building gives the prover only a small budget (D-284)");
    }

    [Test(FullGate = true)]
    private static async Task Building_stops_promptly_when_cancelled_during_a_long_proof(CancellationToken cancellationToken)
    {
        var lines = new List<string>
        {
            "fn main() {",
            "    let a = [1, 2].length",
            "    let b = [1, 2, 3].length",
            "    let s = Set([a, b])",
            "    let t = Set([b, a])",
            "    print(\"{s} {t}\")",
        };
        for (int k = 0; k < 60; k++)
        {
            lines.Add("    print(\"{(" + k.ToString(System.Globalization.CultureInfo.InvariantCulture) + " & a) + b}\")");
        }

        lines.Add("}");
        CoreProgram program = CoreKit.Lower(string.Join("\n", lines) + "\n", "cancel.agni");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromMilliseconds(200));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool cancelled = false;
        try
        {
            await Task.Run(() => Agni.Obligations.Verifier.Verify(program, limit.Token), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            cancelled = true;
        }

        Check.True(cancelled, "the full proof of sixty additions takes longer than 200 ms, so it should be cancelled");
        Check.True(watch.Elapsed < TimeSpan.FromSeconds(5), "cancelling stops the prover inside a proof, not after it: took " + watch.Elapsed);
    }

    private static async Task SameBothWaysAsync(string name, string source, string expectedOutput, CancellationToken cancellationToken)
    {
        string fileName = name + ".agni";
        CheckedFile file = await BindingKit.CheckAsync(source, cancellationToken, fileName).ConfigureAwait(false);
        Check.True(!file.HasErrors, "the program should check without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(file);
        using var output = new StringWriter();
        output.NewLine = "\n";
        CoreRunResult interpreted = await CoreInterpreter.RunMainAsync(program, output, null, cancellationToken).ConfigureAwait(false);
        Check.Equal(CoreRunOutcome.Finished, interpreted.Outcome, name + ": interpreter outcome. " + interpreted.StopMessage);
        Check.Equal(expectedOutput, output.ToString(), name + ": what the interpreter printed");

        using CodeGenKit kit = CodeGenKit.Open(name);
        ProcessResult run = await kit.CompileAndRunAsync(source, fileName, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, name + ": compiled exit code. " + run.Error);
        Check.Equal(expectedOutput, run.Output, name + ": what the compiled program printed");
        Check.Equal(string.Empty, run.Error, name + ": compiled standard error");
    }
}
