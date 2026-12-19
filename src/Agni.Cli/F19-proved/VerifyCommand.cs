using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class VerifyCommand
{
    public const string Detail =
        "Tries to prove every promise of one file, and that no whole-number arithmetic can overflow or divide by zero (the arithmetic checks), with no proof lines written. "
        + "Each promise is listed as Proved, Broken or not sure with the reason; a requires that nothing in the file calls, test blocks included, is listed as no caller yet. A proof counts only when the proof kernel accepted its certificate. "
        + "Broken means the prover's case was turned into concrete inputs and the function really failed when run with them on the reference interpreter; the inputs and the stop are shown. "
        + "A call in a test block that breaks a requires is Broken too, named by the test, once the test block was run and stopped there; --save adds nothing for it, as the test is already in the file. "
        + "An unproved promise is still checked every time the program runs (Guarded), so it never blocks a build. "
        + "Exits 1 if anything is Broken, otherwise 0; existing error codes still apply. --compiled confirms Broken inputs in compiled tests; --save implies --compiled and appends confirmed failing tests. Arithmetic checks that were proved are left out when the program is built, except in pub functions, which keep them until C# callers are checked on entry. Range hints (simple facts such as 0 <= i for a loop counter) are suggested to the prover; "
        + "a hint is used only after the kernel has checked that it holds when the loop starts and stays true each time round. "
        + "--bounded n (1 to " + BoundedLimit + ") also follows every loop up to n times and recursive calls up to n deep: a promise true on all those paths is Bounded, with the bound stated, "
        + "and a promise that fails on one of them is Broken with the real inputs; if every loop is shown to end within n rounds, the promise is Proved.";

    public const string BoundedLimit = "1,000";

    public const string BoundedWord = "Bounded";

    public static int? BoundOf(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input.Options.GetValueOrDefault("--bounded") is { } text && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int bound)
            ? bound
            : null;
    }

    public const string ProvedWord = "Proved";

    public const string NotSureWord = "not sure";

    public const string BrokenWord = "Broken";

    public const string NoCallerWord = "no caller yet";

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool json = input.Json;
        (CheckedFile checkedFile, CoreProgram? program, VerificationReport? report) = await VerifyAsync(source, cancellationToken).ConfigureAwait(false);
        Diagnostic[] diagnostics = [.. checkedFile.AllDiagnostics];
        if (program is null || report is null)
        {
            if (json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "verify", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
                await error.WriteLineAsync(
                    (SingleFileCommands.Summary(source.Path, diagnostics, []) + " Promises are proved once the file has no errors.").AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        int? bound = BoundOf(input);
        BoundedRun? run = bound is { } n ? await BoundedChecks.RunAsync(program, report, n, runMain: true, cancellationToken).ConfigureAwait(false) : null;
        TimeSpan? compiledDuration = null;
        if (input.Options.ContainsKey("--compiled") || input.Options.ContainsKey("--save"))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            List<ObligationResult> confirmed = await ConfirmResultsAsync(
                source, program, [.. report.Results, .. run?.Report.Results ?? []], input.Options.ContainsKey("--save"), cancellationToken).ConfigureAwait(false);
            int plainCount = report.Results.Count;
            if (run is not null)
            {
                run = run with { Report = Verifier.Rebuild(program, run.Report, confirmed[plainCount..]) };
            }

            report = Verifier.Rebuild(program, report, confirmed[..plainCount]);
            compiledDuration = watch.Elapsed;
        }

        if (run is not null)
        {
            report = BoundedVerifier.Merge(program, report, run);
        }

        int code = report.Results.Any(static result => result.Counterexample is not null) ? ExitCodes.Failures : ExitCodes.Success;
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "verify", source.Path, "verified", code, diagnostics, [], w =>
            {
                WriteJson(w, program, report, bound);
                if (compiledDuration is { } duration)
                {
                    w.WriteNumber("compiledDurationMs", (long)duration.TotalMilliseconds);
                }
            }, cancellationToken)
                .ConfigureAwait(false);
            return code;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(Text(source.Path, program, report, bound).AsMemory(), cancellationToken).ConfigureAwait(false);
        if (compiledDuration is { } elapsed)
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Compiled confirmation: {elapsed.TotalSeconds:0.0} s").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    private static async Task<List<ObligationResult>> ConfirmResultsAsync(
        SingleFileCommands.SourceInput source, CoreProgram program, IReadOnlyList<ObligationResult> found, bool save, CancellationToken cancellationToken)
    {
        string text = source.Text.ReplaceLineEndings("\n");
        string original = text;
        var taken = new HashSet<string>(program.Tests.Select(static test => test.Name), StringComparer.Ordinal);
        var results = new List<ObligationResult>();
        foreach (ObligationResult result in found)
        {
            if (result.Counterexample is { Test: { } test } failing)
            {
                results.Add(await ConfirmTestAsync(source, original, result, test, failing, cancellationToken).ConfigureAwait(false));
                continue;
            }

            if (result.Counterexample is not { } broken || program.FindFunction(broken.Function) is not { } function)
            {
                results.Add(result);
                continue;
            }

            if (function.Name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal))
            {
                results.Add(result with
                {
                    Counterexample = null,
                    Reason = "the compiled program was not checked: a test cannot call " + program.ShownName(function.Name) + " by name, so it is not reported as broken",
                });
                continue;
            }

            string body = SavedTest.Body(function, [.. broken.Inputs.Select(static value => value.Text)]);
            string first = broken.Function + " verify failing input";
            string name = first;
            for (int n = 2; taken.Contains(name); n++)
            {
                name = first + " " + n.ToString(CultureInfo.InvariantCulture);
            }

            string candidate = SavedTest.Append(text, name, body);
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timer.CancelAfter(TestCommand.DefaultTimeLimit);
            string? problem;
            try
            {
                problem = await GeneratedTestCommand.RepeatsAsync(source.Path, candidate, name, StopReason.Key(broken.Stop), timer.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                problem = "compiled confirmation timed out";
            }

            results.Add(problem is null ? result : result with
            {
                Counterexample = null,
                Reason = "the compiled program did not fail the same way: " + problem,
            });
            if (save && problem is null && !broken.FixedCall && !text.Contains(" {\n" + body + "}", StringComparison.Ordinal))
            {
                text = candidate;
                taken.Add(name);
            }
        }

        if (!string.Equals(text, original, StringComparison.Ordinal))
        {
            string written = GeneratedTestCommand.UsesWindowsLineEndings(source.Text)
                ? text.ReplaceLineEndings("\r\n")
                : source.Text.TrimEnd(' ', '\t', '\r', '\n') + text[original.TrimEnd(' ', '\t', '\r', '\n').Length..];
            byte[] mark = source.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
            await File.WriteAllBytesAsync(source.Path, [.. mark, .. new UTF8Encoding(false).GetBytes(written)], cancellationToken).ConfigureAwait(false);
        }

        return results;
    }

    private static async Task<ObligationResult> ConfirmTestAsync(
        SingleFileCommands.SourceInput source, string text, ObligationResult result, string test, Counterexample failing, CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(TestCommand.DefaultTimeLimit);
        string? problem;
        try
        {
            problem = await GeneratedTestCommand.RepeatsAsync(source.Path, text, test, StopReason.Key(failing.Stop), timer.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            problem = "compiled confirmation timed out";
        }

        return problem is null ? result : result with
        {
            Counterexample = null,
            Reason = "the compiled test \"" + test + "\" did not stop the same way when run as 'agni test' runs it, so it is not reported as broken",
        };
    }

    public static async Task<(CheckedFile File, CoreProgram? Program, VerificationReport? Report)> VerifyAsync(
        SingleFileCommands.SourceInput source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        SyntaxTree tree = await DeepWork.RunAsync(() => Parser.Parse(new SourceFile(source.Path, source.Text)), cancellationToken).ConfigureAwait(false);
        CheckedFile checkedFile = await ForeignCheck.CheckAsync(tree, TargetProfiles.Default, SingleFileCommands.CompileRoot(), cancellationToken)
            .ConfigureAwait(false);
        if (checkedFile.HasErrors)
        {
            return (checkedFile, null, null);
        }

        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.Lower(checkedFile), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, cancellationToken).ConfigureAwait(false);
        return (checkedFile, program, report);
    }

    public static Func<SyntaxNode, Verdict> VerdictOf(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var proved = new HashSet<TextSpan>(report.Promises.Where(static p => p.Proved).Select(static p => p.Promise.Span));
        var bounded = new HashSet<TextSpan>(report.Promises.Where(static p => p.IsBounded).Select(static p => p.Promise.Span));
        return node => proved.Contains(node.Span) ? Verdict.Proved : bounded.Contains(node.Span) ? Verdict.Bounded : Verdict.Guarded;
    }

    public static Func<SyntaxNode, int?> BoundsOf(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var bounds = report.Promises.Where(static p => p.IsBounded).ToDictionary(static p => p.Promise.Span, static p => p.Bound);
        return node => bounds.GetValueOrDefault(node.Span);
    }

    public static string Counts(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        int proved = report.Promises.Count(static p => p.Proved);
        int overflowProved = report.Overflows.Count(static o => o.Proved);
        int broken = report.Promises.Count(static p => p.IsBroken);
        int overflowBroken = report.Overflows.Count(static o => o.IsBroken);
        int bounded = report.Promises.Count(static p => p.IsBounded);
        int overflowBounded = report.Overflows.Count(static o => o.IsBounded);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{proved} of {report.Promises.Count} {(report.Promises.Count == 1 ? "promise" : "promises")} proved{BoundedCount(bounded)}{BrokenCount(broken)}; {overflowProved} of {report.Overflows.Count} arithmetic {(report.Overflows.Count == 1 ? "check" : "checks")} proved{BoundedCount(overflowBounded)}{BrokenCount(overflowBroken)}.");
    }

    private static string BoundedCount(int bounded) =>
        bounded == 0 ? string.Empty : ", " + bounded.ToString(CultureInfo.InvariantCulture) + " bounded";

    private static string BrokenCount(int broken) =>
        broken == 0 ? string.Empty : ", " + broken.ToString(CultureInfo.InvariantCulture) + " broken";

    public static string Inputs(Counterexample counterexample)
    {
        ArgumentNullException.ThrowIfNull(counterexample);
        return counterexample.Test is not null ? counterexample.Function
            : counterexample.Inputs.Count == 0
            ? counterexample.Function + "()"
            : counterexample.Function + " with " + counterexample.Shown;
    }

    private static string Text(string path, CoreProgram program, VerificationReport report, int? bound)
    {
        var text = new StringBuilder();
        text.Append(path).Append(": ").Append(Counts(report)).Append('\n');
        if (bound is { } n)
        {
            text.Append("Bound: loops followed up to ").Append(n.ToString(CultureInfo.InvariantCulture)).Append(" times, recursive calls up to ")
                .Append(n.ToString(CultureInfo.InvariantCulture)).Append(" deep.\n");
        }

        foreach (PromiseVerdict promise in report.Promises)
        {
            if (promise.NoCaller)
            {
                text.Append(NoCallerWord + "  ").Append(program.ShownName(promise.Function) + "  " + promise.Promise.Text).Append('\n');
                text.Append("          ").Append(promise.Reason).Append('\n');
                continue;
            }

            Line(text, promise.Proved, promise.Counterexample, program.ShownName(promise.Function) + "  " + promise.Promise.Text, promise.Reason, promise.IsBounded ? promise.Bound : null);
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Line(text, loop.Proved, null, program.ShownName(loop.Function) + "  " + loop.Promise.Text, loop.Reason, null);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Line(text, overflow.Proved, overflow.Counterexample, program.ShownName(overflow.Function) + "  " + OverflowText(program, overflow), overflow.Reason, overflow.IsBounded ? overflow.Bound : null);
        }

        return text.ToString();
    }

    private static void Line(StringBuilder text, bool proved, Counterexample? broken, string what, string reason, int? bound)
    {
        if (bound is { } n)
        {
            text.Append(BoundedWord + " ").Append(n.ToString(CultureInfo.InvariantCulture).PadRight(4)).Append(what).Append('\n');
            text.Append("          ").Append(reason).Append('\n');
            return;
        }

        if (broken is not null)
        {
            text.Append(BrokenWord + "    ").Append(what).Append('\n');
            text.Append("          ").Append(reason).Append('\n');
            text.Append("          ").Append(broken.Stop).Append('\n');
            return;
        }

        text.Append(proved ? ProvedWord + "    " : NotSureWord + "  ").Append(what).Append('\n');
        if (!proved)
        {
            text.Append("          ").Append(reason).Append('\n');
        }
    }

    private static string Word(bool proved, Counterexample? broken, int? bound) =>
        broken is not null ? BrokenWord : proved ? ProvedWord : bound is not null ? BoundedWord : NotSureWord;

    private static void WriteBound(Utf8JsonWriter writer, int? bound)
    {
        if (bound is { } n)
        {
            writer.WriteNumber("bound", n);
        }
    }

    private static void WriteCounterexample(Utf8JsonWriter writer, CoreProgram program, Counterexample? broken)
    {
        if (broken is null)
        {
            return;
        }

        writer.WriteStartObject("counterexample");
        writer.WriteString("function", program.ShownName(broken.Function));
        writer.WriteStartArray("inputs");
        foreach (CounterexampleInput input in broken.Inputs)
        {
            writer.WriteStartObject();
            writer.WriteString("name", input.Name);
            writer.WriteString("value", input.Text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteString("stop", broken.Stop);
        writer.WriteEndObject();
    }

    private static string OverflowText(CoreProgram program, OverflowVerdict overflow) =>
        "'" + CoreOperations.Symbol(overflow.Operation.Operation) + "' at " + Verifier.Where(program, overflow.Operation.Span) + overflow.Operation.Operation switch
        {
            CoreOperation.DivideInt => " cannot overflow or divide by zero",
            CoreOperation.RemainderInt => " cannot divide by zero",
            _ => " cannot overflow",
        };

    private static void WriteJson(Utf8JsonWriter writer, CoreProgram program, VerificationReport report, int? bound)
    {
        writer.WriteString("summary", Counts(report));
        if (bound is { } n)
        {
            writer.WriteNumber("bound", n);
        }

        writer.WriteStartArray("promises");
        foreach (PromiseVerdict promise in report.Promises)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(promise.Function));
            writer.WriteString("kind", promise.Promise.Kind == CorePromiseKind.Requires ? "requires" : "ensures");
            writer.WriteString("text", promise.Promise.Text);
            WritePlace(writer, program, promise.Promise.Span);
            writer.WriteString("verdict", promise.NoCaller ? NoCallerWord : Word(promise.Proved, promise.Counterexample, promise.IsBounded ? promise.Bound : null));
            WriteBound(writer, promise.IsBounded ? promise.Bound : null);
            writer.WriteString("reason", promise.Reason);
            WriteCounterexample(writer, program, promise.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("loops");
        foreach (LoopVerdict loop in report.Loops)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(loop.Function));
            writer.WriteString("kind", loop.Promise.IsInvariant ? "invariant" : "decreases");
            writer.WriteString("text", loop.Promise.Text);
            WritePlace(writer, program, loop.Promise.Span);
            writer.WriteString("verdict", loop.Proved ? ProvedWord : NotSureWord);
            if (loop.Failure != LoopFailure.None)
            {
                writer.WriteString("fails", loop.Failure switch
                {
                    LoopFailure.Start => "at-start",
                    LoopFailure.Kept => "not-kept",
                    _ => "not-shrinking",
                });
            }

            writer.WriteString("reason", loop.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("arithmetic");
        foreach (OverflowVerdict overflow in report.Overflows)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(overflow.Function));
            writer.WriteString("operation", CoreOperations.Symbol(overflow.Operation.Operation));
            WritePlace(writer, program, overflow.Operation.Span);
            writer.WriteString("verdict", Word(overflow.Proved, overflow.Counterexample, overflow.IsBounded ? overflow.Bound : null));
            WriteBound(writer, overflow.IsBounded ? overflow.Bound : null);
            writer.WriteString("reason", overflow.Reason);
            WriteCounterexample(writer, program, overflow.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WritePlace(Utf8JsonWriter writer, CoreProgram program, TextSpan span)
    {
        LinePosition position = program.Source.GetPosition(Math.Min(span.Start, program.Source.Text.Length));
        writer.WriteNumber("line", position.Line);
        writer.WriteNumber("column", position.Column);
    }
}
