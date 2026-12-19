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
        "Tries to prove every promise of one file, and that no whole-number arithmetic can overflow, with no proof lines written. "
        + "Each promise is listed as Proved, Broken or not sure with the reason. A proof counts only when the proof kernel accepted its certificate. "
        + "Broken means the prover's case was turned into concrete inputs and the function really failed when run with them on the reference interpreter; the inputs and the stop are shown. "
        + "An unproved promise is still checked every time the program runs (Guarded), so it never blocks a build. "
        + "Overflow checks that were proved are left out when the program is built. --bounded comes with feature F23.";

    public const string ProvedWord = "Proved";

    public const string NotSureWord = "not sure";

    public const string BrokenWord = "Broken";

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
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

        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "verify", source.Path, "verified", ExitCodes.Success, diagnostics, [], w => WriteJson(w, program, report), cancellationToken)
                .ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteAsync(Text(source.Path, program, report).AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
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
        VerificationReport report = await Counterexamples.VerifyAsync(program, cancellationToken).ConfigureAwait(false);
        return (checkedFile, program, report);
    }

    public static Func<SyntaxNode, Verdict> VerdictOf(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var proved = new HashSet<TextSpan>(report.Promises.Where(static p => p.Proved).Select(static p => p.Promise.Span));
        return node => proved.Contains(node.Span) ? Verdict.Proved : Verdict.Guarded;
    }

    public static string Counts(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        int proved = report.Promises.Count(static p => p.Proved);
        int overflowProved = report.Overflows.Count(static o => o.Proved);
        int broken = report.Promises.Count(static p => p.IsBroken);
        int overflowBroken = report.Overflows.Count(static o => o.IsBroken);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{proved} of {report.Promises.Count} {(report.Promises.Count == 1 ? "promise" : "promises")} proved{BrokenCount(broken)}; {overflowProved} of {report.Overflows.Count} overflow {(report.Overflows.Count == 1 ? "check" : "checks")} proved{BrokenCount(overflowBroken)}.");
    }

    private static string BrokenCount(int broken) =>
        broken == 0 ? string.Empty : ", " + broken.ToString(CultureInfo.InvariantCulture) + " broken";

    public static string Inputs(Counterexample counterexample)
    {
        ArgumentNullException.ThrowIfNull(counterexample);
        return counterexample.Inputs.Count == 0
            ? counterexample.Function + "()"
            : counterexample.Function + " with " + counterexample.Shown;
    }

    private static string Text(string path, CoreProgram program, VerificationReport report)
    {
        var text = new StringBuilder();
        text.Append(path).Append(": ").Append(Counts(report)).Append('\n');
        foreach (PromiseVerdict promise in report.Promises)
        {
            Line(text, promise.Proved, promise.Counterexample, promise.Function + "  " + promise.Promise.Text, promise.Reason);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Line(text, overflow.Proved, overflow.Counterexample, overflow.Function + "  " + OverflowText(program, overflow), overflow.Reason);
        }

        return text.ToString();
    }

    private static void Line(StringBuilder text, bool proved, Counterexample? broken, string what, string reason)
    {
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

    private static string Word(bool proved, Counterexample? broken) =>
        broken is not null ? BrokenWord : proved ? ProvedWord : NotSureWord;

    private static void WriteCounterexample(Utf8JsonWriter writer, Counterexample? broken)
    {
        if (broken is null)
        {
            return;
        }

        writer.WriteStartObject("counterexample");
        writer.WriteString("function", broken.Function);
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
        "'" + CoreOperations.Symbol(overflow.Operation.Operation) + "' at " + Verifier.Where(program, overflow.Operation.Span) + " cannot overflow";

    private static void WriteJson(Utf8JsonWriter writer, CoreProgram program, VerificationReport report)
    {
        writer.WriteString("summary", Counts(report));
        writer.WriteStartArray("promises");
        foreach (PromiseVerdict promise in report.Promises)
        {
            writer.WriteStartObject();
            writer.WriteString("function", promise.Function);
            writer.WriteString("kind", promise.Promise.Kind == CorePromiseKind.Requires ? "requires" : "ensures");
            writer.WriteString("text", promise.Promise.Text);
            WritePlace(writer, program, promise.Promise.Span);
            writer.WriteString("verdict", Word(promise.Proved, promise.Counterexample));
            writer.WriteString("reason", promise.Reason);
            WriteCounterexample(writer, promise.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("overflow");
        foreach (OverflowVerdict overflow in report.Overflows)
        {
            writer.WriteStartObject();
            writer.WriteString("function", overflow.Function);
            writer.WriteString("operation", CoreOperations.Symbol(overflow.Operation.Operation));
            WritePlace(writer, program, overflow.Operation.Span);
            writer.WriteString("verdict", Word(overflow.Proved, overflow.Counterexample));
            writer.WriteString("reason", overflow.Reason);
            WriteCounterexample(writer, overflow.Counterexample);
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
