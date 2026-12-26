using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

internal static class VerifyCommand
{
    public const string Detail =
        "Tries to prove every promise of the program, and that no whole-number arithmetic can overflow or divide by zero (the arithmetic checks), with no proof lines written. "
        + "Each promise is listed as Proved, Broken or not sure with the reason; a requires that nothing in the program calls, test blocks included, is listed as no caller yet. A proof counts only when the proof kernel accepted its certificate. "
        + "Each '.unwrap()' in a function is listed the same way, and so is each .NET call that may stop the program: one bound without a Result, or one given a number that may be too big for it. The exit code of main is listed when it may be outside 0 to 255 or is not a fixed number. Each 'assert' in a function (not in a test) is listed too, as Proved, Broken or not sure; it is still checked every time the program runs, Proved or not. "
        + "Broken means the prover's case was turned into concrete inputs and the function really failed when run with them on the reference interpreter; the inputs and the stop are shown. "
        + "A call in a test block that breaks a requires is Broken too, named by the test, once the test block was run and stopped there; --save adds nothing for it, as the test is already in the file. "
        + "An unproved promise is still checked every time the program runs (Guarded), so it never blocks a build. "
        + "Exits 1 if anything is Broken, otherwise 0; existing error codes still apply. With --all-proved it also exits 1 when anything is not Proved, or when a function may never finish, and names that function. --compiled confirms Broken inputs in compiled tests; --save implies --compiled and appends confirmed failing tests. Arithmetic checks that were proved are left out when the program is built, except in pub functions, which keep them until C# callers are checked on entry. Range hints (simple facts such as 0 <= i for a loop counter) are suggested to the prover; "
        + "a hint is used only after the kernel has checked that it holds when the loop starts and stays true each time round. "
        + "--bounded n (1 to " + BoundedLimit + ") also follows every loop up to n times and recursive calls up to n deep: a promise or assert true on all those paths is Bounded, with the bound stated, "
        + "and one that fails on one of them is Broken with the real inputs; if every loop is shown to end within n rounds, it is Proved.";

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

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        bool json = input.Json;
        if (input.Options.ContainsKey(LibraryVerification.Option))
        {
            IReadOnlyList<string> problems = await LibraryVerification.CheckAsync(ProjectTarget.Project, cancellationToken).ConfigureAwait(false);
            if (problems.Count > 0)
            {
                if (json)
                {
                    await SingleFileCommands.WriteJsonAsync(output, "verify", source.Path, "errors", ExitCodes.Failures,
                        [.. checkedProgram.AllDiagnostics], problems, w => w.WriteBoolean("allProved", false), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await SingleFileCommands.WriteDiagnosticsAsync(error, [.. checkedProgram.AllDiagnostics], problems, cancellationToken).ConfigureAwait(false);
                }

                return ExitCodes.Failures;
            }
        }

        VerifyProgress? progress = VerifyProgress.ForTerminal(error, json);
        var runs = new ReplayRuns();
        CoreProgram? program;
        VerificationReport? report;
        BoundedRun? run = null;
        int? bound = BoundOf(input);
        try
        {
            Agni.Cache.FolderCertificateStore? store = ProofCache.Open(input, source.Path);
            try
            {
                (program, report) = await VerifyAsync(checkedProgram, runs, progress is null ? null : p => progress.Report(string.Empty, p), store, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ProofCache.Close(store);
            }

            if (program is not null && report is not null && bound is { } n)
            {
                run = await BoundedChecks.RunAsync(
                    program, report, n, runMain: true, runs, progress is null ? null : p => progress.Report(VerifyProgress.BoundedStage, p), cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            progress?.Finish();
        }

        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        if (program is null || report is null)
        {
            if (reportPath is not null)
            {
                await SingleFileCommands.WriteReportAsync(reportPath, diagnostics.Select(SarifEntry.FromDiagnostic), cancellationToken).ConfigureAwait(false);
            }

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

        IReadOnlyList<HoleView> holes = ProgramCommands.Holes(checkedProgram, program);
        TimeSpan? compiledDuration = null;
        if (input.Options.ContainsKey("--compiled") || input.Options.ContainsKey("--save"))
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            (List<ObligationResult> confirmed, List<LoopVerdict> loops) = await ConfirmResultsAsync(
                source, program, [.. report.Results, .. run?.Report.Results ?? []], report.Loops, input.Options.ContainsKey("--save"), cancellationToken).ConfigureAwait(false);
            report = report with { Loops = loops };
            int plainCount = report.Results.Count;
            if (run is not null)
            {
                run = run with { Report = Verifier.RebuildReport(program, run.Report, confirmed[plainCount..], cancellationToken) };
            }

            report = Verifier.RebuildReport(program, report, confirmed[..plainCount], cancellationToken);
            compiledDuration = watch.Elapsed;
        }

        if (run is not null)
        {
            report = BoundedVerifier.Merge(program, report, run);
        }

        report = WrittenVerdicts.ForReport(program, report);
        bool wantsAllProved = input.Options.ContainsKey(AllProvedOption);
        IReadOnlyList<EndlessFunction> endless = json || wantsAllProved ? Termination.MayNotFinish(program, report.OnlyFunctions, cancellationToken) : [];
        bool allProved = report.AllProved && endless.Count == 0;
        if (reportPath is not null)
        {
            await SingleFileCommands.WriteReportAsync(reportPath, ToSarifEntries(program, report, diagnostics), cancellationToken).ConfigureAwait(false);
        }

        int code = report.Results.Any(static result => result.Counterexample is not null) || report.Loops.Any(static loop => loop.IsBroken) || (wantsAllProved && !allProved) ? ExitCodes.Failures : ExitCodes.Success;
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "verify", source.Path, "verified", code, diagnostics, [], w =>
            {
                w.WriteBoolean("allProved", allProved);
                WriteEndless(w, program, endless);
                WriteJson(w, program, report, bound);
                ProofOutput.WriteJson(w, program, report, holes);
                if (compiledDuration is { } duration)
                {
                    w.WriteNumber("compiledDurationMs", (long)duration.TotalMilliseconds);
                }
            }, cancellationToken)
                .ConfigureAwait(false);
            return code;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        foreach (CheckedFile file in ProgramCommands.InFileOrder(checkedProgram))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SourceFile current = file.Tree.File;
            VerificationReport local = ProgramCommands.ForFile(program, report, current, includeLibraryRequires: true);
            await output.WriteAsync((Text(current == program.Source ? source.Path : ShownPaths.FromEntry(source.Path, current.Path), program, local, bound) + ProofOutput.Text(local, holes, program)).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        if (wantsAllProved)
        {
            var lines = new StringBuilder();
            foreach (EndlessFunction function in endless)
            {
                Line(lines, false, null, program.ShownName(function.Function) + "  always finishes at " + Verifier.Where(program, function.Span), function.Reason, null);
            }

            await output.WriteAsync(lines, cancellationToken).ConfigureAwait(false);
        }

        if (wantsAllProved && !allProved)
        {
            await output.WriteLineAsync(NotAllProvedLine.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        if (compiledDuration is { } elapsed)
        {
            await output.WriteLineAsync(string.Create(CultureInfo.InvariantCulture, $"Compiled confirmation: {elapsed.TotalSeconds:0.0} s").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    public const string AllProvedOption = "--all-proved";

    public const string NotAllProvedLine = "Not everything is Proved, so --all-proved fails.";

    internal static void WriteEndless(Utf8JsonWriter writer, CoreProgram program, IReadOnlyList<EndlessFunction> endless)
    {
        writer.WriteStartArray("mayNotFinish");
        foreach (EndlessFunction function in endless)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(function.Function));
            writer.WriteString("id", StableId(program, function.Function));
            WritePlace(writer, program, function.Span);
            writer.WriteString("reason", function.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    public const string KeeperNotConfirmedNote =
        "this could not be confirmed in compiled code or saved as a test yet, because its inputs hold a keeper; the run on the reference interpreter stopped as shown";

    public const string OnItsOwnNote =
        "this could not be confirmed in compiled code or saved as a test, because when the program runs it stops first at an earlier line this one leans on; the run on the reference interpreter, passing over that earlier line, stopped as shown";

    public const string ExitCodeNotConfirmedNote =
        "this could not be confirmed in compiled code or saved as a test, because a test that calls main only gets the number back; the run on the reference interpreter stopped as shown";

    public static string NotConfirmedNote(string shown) =>
        "this could not be confirmed in compiled code or saved as a test, because a test cannot call " + shown + " by name; the run on the reference interpreter stopped as shown";

    private sealed class Saving(SingleFileCommands.SourceInput source, string? ownerModule, HashSet<string> taken)
    {
        public SingleFileCommands.SourceInput Source { get; } = source;

        public string? OwnerModule { get; } = ownerModule;

        public string Original { get; } = source.Text.ReplaceLineEndings("\n");

        public string Text { get; set; } = source.Text.ReplaceLineEndings("\n");

        public HashSet<string> Taken { get; } = taken;

        public List<int> SavedResults { get; } = [];

        public List<int> SavedLoops { get; } = [];
    }

    private static async Task<(List<ObligationResult> Results, List<LoopVerdict> Loops)> ConfirmResultsAsync(
        SingleFileCommands.SourceInput source, CoreProgram program, IReadOnlyList<ObligationResult> found, IReadOnlyList<LoopVerdict> loops, bool save, CancellationToken cancellationToken)
    {
        var saves = new Dictionary<string, Saving>(StringComparer.Ordinal);

        async Task<Saving> SavingForAsync(CoreFunction function, CancellationToken token)
        {
            CoreModuleSource? module = program.ModuleAt(function.Span);
            SourceFile owner = module?.File ?? program.Source;
            if (saves.TryGetValue(owner.Path, out Saving? existing))
            {
                return existing;
            }

            bool entry = owner == program.Source;
            SingleFileCommands.SourceInput input = entry ? source
                : new SingleFileCommands.SourceInput(owner.Path, await File.ReadAllBytesAsync(owner.Path, token).ConfigureAwait(false));
            var taken = new HashSet<string>(program.Tests.Where(t => program.SourceAt(t.Span) == owner).Select(program.NameInFile), StringComparer.Ordinal);
            var saved = new Saving(input, module?.Name, taken);
            saves.Add(owner.Path, saved);
            return saved;
        }
        var results = new List<ObligationResult>();
        foreach (ObligationResult result in found)
        {
            if (result.Counterexample is { OnItsOwn: true } leaning)
            {
                results.Add(result with { Counterexample = leaning with { Note = (leaning.Note is { } own ? own + "; " : string.Empty) + OnItsOwnNote } });
                continue;
            }

            if (result is { Counterexample: { } exit, Obligation.Check.IsExitCode: true })
            {
                results.Add(result with { Counterexample = exit with { Note = ExitCodeNotConfirmedNote } });
                continue;
            }

            if (result.Counterexample is { Test: { } test } failing && program.FindTest(test) is { } writtenTest)
            {
                Saving saved = await SavingForAsync(writtenTest, cancellationToken).ConfigureAwait(false);
                results.Add(await ConfirmTestAsync(saved, result, program.NameInFile(writtenTest), failing, cancellationToken).ConfigureAwait(false));
                continue;
            }

            if (result.Counterexample is not { } broken || program.FindFunction(broken.Function) is not { } function)
            {
                results.Add(result);
                continue;
            }

            if (function.Name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal))
            {
                results.Add(result with { Counterexample = broken with { Note = NotConfirmedNote(program.ShownName(function.Name)) } });
                continue;
            }

            if (function.Parameters.Any(p => program.FindDataType(p.Type.Name) is { IsKeeper: true }))
            {
                results.Add(result with { Counterexample = broken with { Note = KeeperNotConfirmedNote } });
                continue;
            }

            Saving saving = await SavingForAsync(function, cancellationToken).ConfigureAwait(false);
            string before = saving.Text;
            Confirmation confirmation = await ConfirmCaseAsync(function with { Name = program.NameInFile(function) }, broken, save, saving, cancellationToken).ConfigureAwait(false);
            if (!ReferenceEquals(before, saving.Text))
            {
                saving.SavedResults.Add(results.Count);
            }

            results.Add(result with
            {
                Counterexample = confirmation.Apply(broken),
                Reason = confirmation.Mismatch is { } mismatch ? "the compiled program did not fail the same way: " + mismatch : result.Reason,
            });
        }

        var confirmedLoops = new List<LoopVerdict>(loops.Count);
        foreach (LoopVerdict loop in loops)
        {
            if (loop.Counterexample is not { } broken)
            {
                confirmedLoops.Add(loop);
                continue;
            }

            if (broken.Test is { } test && program.FindTest(test) is { } writtenTest)
            {
                Saving saved = await SavingForAsync(writtenTest, cancellationToken).ConfigureAwait(false);
                Confirmation repeated = await RepeatsAsync(saved, saved.Original, program.NameInFile(writtenTest), broken, cancellationToken).ConfigureAwait(false);
                confirmedLoops.Add(loop with
                {
                    Counterexample = repeated.Apply(broken),
                    Reason = repeated.Mismatch is null ? loop.Reason : TestMismatch(test),
                });
                continue;
            }

            if (program.FindFunction(broken.Function) is not { } function || function.Name.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal))
            {
                confirmedLoops.Add(loop with { Counterexample = broken with { Note = NotConfirmedNote(program.ShownName(broken.Function)) } });
                continue;
            }

            Saving saving = await SavingForAsync(function, cancellationToken).ConfigureAwait(false);
            string before = saving.Text;
            Confirmation confirmation = await ConfirmCaseAsync(function with { Name = program.NameInFile(function) }, broken, save, saving, cancellationToken).ConfigureAwait(false);
            if (!ReferenceEquals(before, saving.Text))
            {
                saving.SavedLoops.Add(confirmedLoops.Count);
            }

            confirmedLoops.Add(loop with
            {
                Counterexample = confirmation.Apply(broken),
                Reason = confirmation.Mismatch is { } mismatch ? "the compiled program did not fail the same way: " + mismatch : loop.Reason,
            });
        }

        foreach (Saving saving in saves.Values.Where(saved => saved.Text != saved.Original))
        {
            SingleFileCommands.SourceInput input = saving.Source;
            string written = SavedTestBodies.Written(input.Text, saving.Original, saving.Text);
            byte[] mark = input.HasByteOrderMark ? [0xEF, 0xBB, 0xBF] : [];
            try
            {
                await SavedTestBodies.ReplaceAsync(input.Path, input.Bytes, [.. mark, .. new UTF8Encoding(false).GetBytes(written)], cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
            {
                string note = "the failing test was not saved: " + FileProblem.NotWritten(input.Path, exception);
                foreach (int index in saving.SavedResults)
                {
                    if (results[index].Counterexample is { } broken)
                    {
                        results[index] = results[index] with { Counterexample = broken with { Note = Joined(broken.Note, note) } };
                    }
                }

                foreach (int index in saving.SavedLoops)
                {
                    if (confirmedLoops[index].Counterexample is { } broken)
                    {
                        confirmedLoops[index] = confirmedLoops[index] with { Counterexample = broken with { Note = Joined(broken.Note, note) } };
                    }
                }
            }
        }

        return (results, confirmedLoops);
    }

    private static string Joined(string? first, string second) => first is null ? second : first + "; " + second;

    private readonly record struct Confirmation(string? Mismatch, string? Unavailable = null)
    {
        public Counterexample? Apply(Counterexample broken) => Mismatch is not null ? null
            : Unavailable is { } note ? broken with { Note = Joined(broken.Note, note) } : broken;
    }

    private static async Task<Confirmation> ConfirmCaseAsync(
        CoreFunction function, Counterexample broken, bool save, Saving saving, CancellationToken cancellationToken)
    {
        string body = broken.TwinBody ?? SavedTest.Body(function, [.. broken.Inputs.Select(static value => value.Source)]);
        string first = function.Name + " verify failing input";
        string name = first;
        for (int n = 2; saving.Taken.Contains(name); n++)
        {
            name = first + " " + n.ToString(CultureInfo.InvariantCulture);
        }

        string candidate = SavedTest.Append(saving.Text, name, body);
        Confirmation confirmation = await RepeatsAsync(saving, candidate, name, broken, cancellationToken).ConfigureAwait(false);
        if (save && confirmation is { Mismatch: null, Unavailable: null } && !broken.FixedCall && !saving.Text.Contains(" {\n" + body + "}", StringComparison.Ordinal))
        {
            saving.Text = candidate;
            saving.Taken.Add(name);
        }

        return confirmation;
    }

    private static async Task<Confirmation> RepeatsAsync(Saving saving, string text, string test, Counterexample broken, CancellationToken cancellationToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timer.CancelAfter(TestCommand.DefaultTimeLimit);
        try
        {
            string key = broken.TwinStopKey ?? StopReason.Key(broken.Stop);
            (string? mismatch, string? unavailable) = await GeneratedTestCommand.RepeatsAsync(
                saving.Source.Path, text, test, key, timer.Token, saving.OwnerModule).ConfigureAwait(false);
            return new Confirmation(mismatch, unavailable);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new Confirmation("compiled confirmation timed out");
        }
        catch (FileWriteException exception)
        {
            return new Confirmation(null, GeneratedTestCommand.ConfirmationWriteProblem(exception));
        }
    }

    private static async Task<ObligationResult> ConfirmTestAsync(
        Saving saving, ObligationResult result, string test, Counterexample failing, CancellationToken cancellationToken)
    {
        Confirmation confirmation = await RepeatsAsync(saving, saving.Original, test, failing, cancellationToken).ConfigureAwait(false);
        return result with
        {
            Counterexample = confirmation.Apply(failing),
            Reason = confirmation.Mismatch is null ? result.Reason : TestMismatch(test),
        };
    }

    private static string TestMismatch(string test) =>
        "the compiled test \"" + test + "\" did not stop the same way when run as 'agni test' runs it, so it is not reported as broken";

    internal static Task<(CoreProgram? Program, VerificationReport? Report)> VerifyAsync(
        CheckedProgram checkedProgram, ReplayRuns runs, Action<ProofProgress>? progress, CancellationToken cancellationToken) =>
        VerifyAsync(checkedProgram, runs, progress, null, cancellationToken);

    internal static async Task<(CoreProgram? Program, VerificationReport? Report)> VerifyAsync(
        CheckedProgram checkedProgram, ReplayRuns runs, Action<ProofProgress>? progress, Agni.Cache.ICertificateStore? store, CancellationToken cancellationToken)
    {
        if (checkedProgram.HasErrors)
        {
            return (null, null);
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.LowerProgram(checkedProgram, cancellationToken), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(
            program, new VerifyOptions { CertificateStore = store }, runMain: true, runs, progress, SolverBudget.Default, cancellationToken).ConfigureAwait(false);
        return (program, report);
    }

    public static Func<SyntaxNode, Verdict> VerdictOf(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var proved = new HashSet<TextSpan>(report.Promises.Where(static p => p.Proved && !p.IsTwin).Select(static p => p.Promise.Span));
        var bounded = new HashSet<TextSpan>(report.Promises.Where(static p => p.IsBounded && !p.IsTwin).Select(static p => p.Promise.Span));
        return node => proved.Contains(node.Span) ? Verdict.Proved : bounded.Contains(node.Span) ? Verdict.Bounded : Verdict.Guarded;
    }

    public static Func<SyntaxNode, int?> BoundsOf(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var bounds = report.Promises.Where(static p => p.IsBounded && !p.IsTwin).ToDictionary(static p => p.Promise.Span, static p => p.Bound);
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
            $"{proved} of {report.Promises.Count} {(report.Promises.Count == 1 ? "promise" : "promises")} proved{BoundedCount(bounded)}{BrokenCount(broken)}; {overflowProved} of {report.Overflows.Count} arithmetic {(report.Overflows.Count == 1 ? "check" : "checks")} proved{BoundedCount(overflowBounded)}{BrokenCount(overflowBroken)}{LoopCount(report)}{CheckCount(report.Asserts, "assert")}{CheckCount(report.RangeFits, "range fit check")}{CheckCount(report.Unwraps, "unwrap")}{CheckCount(report.ExitCodes, "exit code check")}{DotNetCount(report)}{KeeperCount(report)}{ProofOutput.Count(report)}.");
    }

    public static bool AnyBroken(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report.Promises.Any(static p => p.IsBroken) || report.Overflows.Any(static o => o.IsBroken) || report.Loops.Any(static l => l.IsBroken)
            || report.InnerChecks.Any(static a => a.IsBroken) || report.Keepers.Any(static k => k.IsBroken);
    }

    private static string KeeperCount(VerificationReport report)
    {
        if (report.Keepers.Count == 0)
        {
            return string.Empty;
        }

        int proved = report.Keepers.Count(static k => k.Proved);
        int bounded = report.Keepers.Count(static k => k.IsBounded);
        int broken = report.Keepers.Count(static k => k.IsBroken);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"; {proved} of {report.Keepers.Count} keeper invariant {(report.Keepers.Count == 1 ? "check" : "checks")} proved{BoundedCount(bounded)}{BrokenCount(broken)}");
    }

    private static string CheckCount(IReadOnlyList<AssertVerdict> checks, string name)
    {
        if (checks.Count == 0)
        {
            return string.Empty;
        }

        int proved = checks.Count(static a => a.Proved);
        int bounded = checks.Count(static a => a.IsBounded);
        int broken = checks.Count(static a => a.IsBroken);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"; {proved} of {checks.Count} {name}{(checks.Count == 1 ? string.Empty : "s")} proved{BoundedCount(bounded)}{BrokenCount(broken)}");
    }

    private static string DotNetCount(VerificationReport report) =>
        report.DotNetCalls.Count == 0
            ? string.Empty
            : string.Create(CultureInfo.InvariantCulture, $"; {report.DotNetCalls.Count} .NET {(report.DotNetCalls.Count == 1 ? "call" : "calls")} may stop the program");

    internal static string DotNetText(CoreProgram program, DotNetCallVerdict call) =>
        ".NET call " + call.Call.Target.FullMemberName + " at " + Verifier.Where(program, call.Call.Span) + " may stop the program";

    private static string LoopCount(VerificationReport report)
    {
        if (report.Loops.Count == 0)
        {
            return string.Empty;
        }

        int proved = report.Loops.Count(static l => l.Proved);
        int broken = report.Loops.Count(static l => l.IsBroken);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"; {proved} of {report.Loops.Count} loop {(report.Loops.Count == 1 ? "promise" : "promises")} proved{BrokenCount(broken)}");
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
            ? counterexample.CalledText
            : (counterexample.Function.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal) ? "the function value" : counterexample.Function)
                + " with " + counterexample.Shown;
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
                text.Append(NoCallerWord + "  ").Append(program.ShownName(promise.Function) + "  " + ShownPromise(promise.Promise)).Append('\n');
                text.Append("          ").Append(promise.Reason).Append('\n');
                continue;
            }

            Line(text, promise.Proved, promise.Counterexample, program.ShownName(promise.Function) + "  " + ShownPromise(promise.Promise), promise.Reason, promise.IsBounded ? promise.Bound : null);
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            Line(text, loop.Proved, loop.Counterexample, program.ShownName(loop.Function) + "  " + loop.Promise.Text, loop.Reason, null);
        }

        foreach (AssertVerdict assert in report.InnerChecks)
        {
            Line(text, assert.Proved, assert.Counterexample, program.ShownName(assert.Function) + "  " + AssertText(program, assert), assert.Reason, assert.IsBounded ? assert.Bound : null);
        }

        foreach (DotNetCallVerdict call in report.DotNetCalls)
        {
            Line(text, false, null, program.ShownName(call.Function) + "  " + DotNetText(program, call), call.Reason, null);
        }

        foreach (KeeperVerdict keeper in report.Keepers)
        {
            Line(text, keeper.Proved, keeper.Counterexample, program.ShownName(keeper.Function) + "  " + keeper.Shown + " at " + Verifier.Where(program, keeper.Check.Span), keeper.Reason, keeper.IsBounded ? keeper.Bound : null);
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            Line(text, overflow.Proved, overflow.Counterexample, program.ShownName(overflow.Function) + "  " + OverflowText(program, overflow), overflow.Reason, overflow.IsBounded ? overflow.Bound : null);
        }

        return text.ToString();
    }

    private static string ShownPromise(CorePromise promise) =>
        promise.DisplayText?.Replace("\n", "\n          ", StringComparison.Ordinal) ?? promise.Text;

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
            if (broken.Note is { } note)
            {
                text.Append("          ").Append(note).Append('\n');
            }

            return;
        }

        text.Append(proved ? ProvedWord + "    " : NotSureWord + "  ").Append(what).Append('\n');
        if (!proved)
        {
            AppendReason(text, reason);
        }
    }

    internal static void AppendReason(StringBuilder text, string reason)
    {
        const int width = 90;
        const string indent = "          ";
        foreach (string line in reason.ReplaceLineEndings("\n").Split('\n'))
        {
            ReadOnlySpan<char> rest = line.AsSpan();
            while (rest.Length > width)
            {
                int split = rest[..(width + 1)].LastIndexOf(' ');
                if (split <= 0)
                {
                    int next = rest[width..].IndexOf(' ');
                    if (next < 0)
                    {
                        break;
                    }

                    split = width + next;
                }

                text.Append(indent).Append(rest[..split]).Append('\n');
                rest = rest[(split + 1)..].TrimStart();
            }

            text.Append(indent).Append(rest).Append('\n');
        }
    }

    internal static string Word(bool proved, Counterexample? broken, int? bound) =>
        broken is not null ? BrokenWord : proved ? ProvedWord : bound is not null ? BoundedWord : NotSureWord;

    private static void WriteBound(Utf8JsonWriter writer, int? bound)
    {
        if (bound is { } n)
        {
            writer.WriteNumber("bound", n);
        }
    }

    internal static void WriteCounterexample(Utf8JsonWriter writer, CoreProgram program, Counterexample? broken)
    {
        if (broken is null)
        {
            return;
        }

        writer.WriteStartObject("counterexample");
        writer.WriteString("function", program.ShownName(broken.Function));
        writer.WriteString("id", StableId(program, broken.Function));
        CoreFunction? function = broken.Test is { } test ? program.FindTest(test) : program.FindFunction(broken.Function);
        WriteFile(writer, program, function is null ? program.Source.Path : program.SourceAt(function.Span).Path);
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
        if (broken.Note is { } note)
        {
            writer.WriteString("note", note);
        }

        writer.WriteEndObject();
    }

    public static string StableId(CoreProgram program, string function)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(function);
        int mark = function.LastIndexOf('$');
        if (!function.StartsWith(LiftedFunctions.Prefix, StringComparison.Ordinal) || mark <= LiftedFunctions.Prefix.Length || program.FindFunction(function) is not { } lifted)
        {
            return program.ShownName(function);
        }

        LinePosition position = program.PositionAt(lifted.Span.Start, lifted.Span);
        return StableId(program, function[LiftedFunctions.Prefix.Length..mark]) + ".fn@"
            + position.Line.ToString(CultureInfo.InvariantCulture) + ":" + position.Column.ToString(CultureInfo.InvariantCulture);
    }

    internal static string AssertText(CoreProgram program, AssertVerdict assert) =>
        CheckText(assert.Check) + " at " + Verifier.Where(program, assert.Check.Span);

    internal static string CheckText(CoreCheck check) =>
        check.IsRangeFit ? "value fits " + check.Promiser + " where " + check.Description
        : check.IsUnwrap ? check.Description + (check.Kind == CoreCheckKind.Present ? " finds a value" : " never meets a failure")
        : check.IsExitCode ? check.Description
        : "assert " + check.Description;

    internal static string OperationShown(CoreOperation operation) => operation switch
    {
        CoreOperation.TextPart or CoreOperation.ListSlice => "[..]",
        CoreOperation.TextAt or CoreOperation.ListGet or CoreOperation.ListSet => "[]",
        _ => CoreOperations.Symbol(operation),
    };

    internal static string OverflowText(CoreProgram program, OverflowVerdict overflow) =>
        "'" + OperationShown(overflow.Operation.Operation) + "' at " + Verifier.Where(program, overflow.Operation.Span) + overflow.Operation.Operation switch
        {
            CoreOperation.RoundToInt => " fits in Int",
            CoreOperation.DivideInt => " cannot overflow or divide by zero",
            CoreOperation.RemainderInt => " cannot divide by zero",
            CoreOperation.ShiftLeft or CoreOperation.ShiftRight => " has a count from 0 to 63",
            CoreOperation.TextPart or CoreOperation.TextAt => " stays inside the text",
            CoreOperation.TextSplit or CoreOperation.TextReplace => " never looks for an empty text",
            CoreOperation.ListSlice or CoreOperation.ListGet or CoreOperation.ListSet => " stays inside the list",
            _ => " cannot overflow",
        };

    internal static void WriteJson(Utf8JsonWriter writer, CoreProgram program, VerificationReport report, int? bound)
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
            writer.WriteString("id", StableId(program, promise.Function));
            writer.WriteString("kind", promise.IsTwin ? "twin" : promise.Promise.Kind == CorePromiseKind.Requires ? "requires" : "ensures");
            writer.WriteString("text", promise.Promise.Text);
            WritePlace(writer, program, promise.Promise.Span);
            writer.WriteString("verdict", promise.NoCaller ? NoCallerWord : Word(promise.Proved, promise.Counterexample, promise.IsBounded ? promise.Bound : null));
            WriteBound(writer, promise.IsBounded ? promise.Bound : null);
            writer.WriteString("reason", promise.Reason);
            WriteReasonCode(writer, promise.Reason);
            WriteSearchInputCount(writer, promise.SearchInputCount);
            WriteCounterexample(writer, program, promise.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("loops");
        foreach (LoopVerdict loop in report.Loops)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(loop.Function));
            writer.WriteString("id", StableId(program, loop.Function));
            writer.WriteString("kind", loop.Promise.IsInvariant ? "invariant" : "decreases");
            writer.WriteString("text", loop.Promise.Text);
            WritePlace(writer, program, loop.Promise.Span);
            writer.WriteString("verdict", Word(loop.Proved, loop.Counterexample, null));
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
            WriteReasonCode(writer, loop.Reason);
            WriteSearchInputCount(writer, loop.SearchInputCount);
            WriteCounterexample(writer, program, loop.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteKeepers(writer, program, report);
        writer.WriteStartArray("arithmetic");
        foreach (OverflowVerdict overflow in report.Overflows)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(overflow.Function));
            writer.WriteString("id", StableId(program, overflow.Function));
            writer.WriteString("operation", OperationShown(overflow.Operation.Operation));
            WritePlace(writer, program, overflow.Operation.Span);
            writer.WriteString("verdict", Word(overflow.Proved, overflow.Counterexample, overflow.IsBounded ? overflow.Bound : null));
            WriteBound(writer, overflow.IsBounded ? overflow.Bound : null);
            writer.WriteString("reason", overflow.Reason);
            WriteReasonCode(writer, overflow.Reason);
            WriteSearchInputCount(writer, overflow.SearchInputCount);
            WriteCounterexample(writer, program, overflow.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        WriteCheckVerdicts(writer, program, "asserts", report.Asserts);
        WriteCheckVerdicts(writer, program, "rangeFits", report.RangeFits);
        WriteCheckVerdicts(writer, program, "unwraps", report.Unwraps);
        WriteCheckVerdicts(writer, program, "exitCodes", report.ExitCodes);
        writer.WriteStartArray("dotNetCalls");
        foreach (DotNetCallVerdict call in report.DotNetCalls)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(call.Function));
            writer.WriteString("id", StableId(program, call.Function));
            writer.WriteString("method", call.Call.Target.FullMemberName);
            WritePlace(writer, program, call.Call.Span);
            writer.WriteString("verdict", NotSureWord);
            writer.WriteString("reason", call.Reason);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteCheckVerdicts(Utf8JsonWriter writer, CoreProgram program, string name, IReadOnlyList<AssertVerdict> checks)
    {
        writer.WriteStartArray(name);
        foreach (AssertVerdict assert in checks)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(assert.Function));
            writer.WriteString("id", StableId(program, assert.Function));
            writer.WriteString("text", assert.Check.Description);
            if (assert.Check.IsRangeFit)
            {
                writer.WriteString("type", assert.Check.Promiser);
            }

            WritePlace(writer, program, assert.Check.Span);
            writer.WriteString("verdict", Word(assert.Proved, assert.Counterexample, assert.IsBounded ? assert.Bound : null));
            WriteBound(writer, assert.IsBounded ? assert.Bound : null);
            writer.WriteString("reason", assert.Reason);
            WriteReasonCode(writer, assert.Reason);
            WriteSearchInputCount(writer, assert.SearchInputCount);
            WriteCounterexample(writer, program, assert.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }

    private static void WriteKeepers(Utf8JsonWriter writer, CoreProgram program, VerificationReport report)
    {
        if (report.Keepers.Count == 0)
        {
            return;
        }

        writer.WriteStartArray("keepers");
        foreach (KeeperVerdict keeper in report.Keepers)
        {
            writer.WriteStartObject();
            writer.WriteString("function", program.ShownName(keeper.Function));
            writer.WriteString("id", StableId(program, keeper.Function));
            writer.WriteString("kind", keeper.AtMaking ? "made" : "visit");
            writer.WriteString("keeper", keeper.Keeper);
            writer.WriteString("text", keeper.Check.Description);
            WritePlace(writer, program, keeper.Check.Span);
            writer.WriteString("verdict", Word(keeper.Proved, keeper.Counterexample, keeper.IsBounded ? keeper.Bound : null));
            WriteBound(writer, keeper.IsBounded ? keeper.Bound : null);
            writer.WriteString("reason", keeper.Reason);
            WriteReasonCode(writer, keeper.Reason);
            WriteSearchInputCount(writer, keeper.SearchInputCount);
            WriteCounterexample(writer, program, keeper.Counterexample);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
    }


    private static string JsonFile(CoreProgram program, string path) =>
        ShownPaths.FromEntry(program.Source.Path, ShownPaths.Source(path));

    private static void WriteSearchInputCount(Utf8JsonWriter writer, int? count)
    {
        if (count is { } searched)
        {
            writer.WriteNumber("searchInputCount", searched);
        }
    }

    internal static void WriteReasonCode(Utf8JsonWriter writer, string reason)
    {
        if (Limits.CodeIn(reason) is { } code)
        {
            writer.WriteString("reasonCode", code);
        }
    }

    private static void WriteFile(Utf8JsonWriter writer, CoreProgram program, string path)
    {
        string entry = ShownPaths.Slashes(program.Source.Path);
        bool package = program.Modules?.Positions.Any(module => module.IsPackage && module.File.Path == path) == true;
        writer.WriteString("file", package ? entry : JsonFile(program, path));
        if (package)
        {
            writer.WriteString("sourceFile", path);
        }

        if (!string.Equals(path, program.Source.Path, StringComparison.Ordinal))
        {
            writer.WriteString("entryFile", entry);
        }
    }

    internal static void WritePlace(Utf8JsonWriter writer, CoreProgram program, TextSpan span)
    {
        LinePosition position = program.PositionAt(span.Start, span);
        WriteFile(writer, program, program.SourceAt(span).Path);
        writer.WriteNumber("line", position.Line);
        writer.WriteNumber("column", position.Column);
    }

    internal static IReadOnlyList<SarifEntry> ToSarifEntries(CoreProgram program, VerificationReport report, IEnumerable<Diagnostic> diagnostics)
    {
        var entries = new List<SarifEntry>();
        foreach (Diagnostic diagnostic in diagnostics)
        {
            entries.Add(SarifEntry.FromDiagnostic(diagnostic));
        }

        foreach (PromiseVerdict promise in report.Promises)
        {
            if (promise.Proved && !promise.IsBroken && !promise.IsBounded && !promise.NoCaller)
            {
                continue;
            }

            LinePosition pos = program.PositionAt(promise.Promise.Span.Start, promise.Promise.Span);
            string filePath = program.SourceAt(promise.Promise.Span).Path;
            string code = promise.IsBroken ? "AGNI3120" : "AGNI3121";
            string title = promise.IsBroken ? "Promise broken" : "Promise not proved";
            Severity severity = promise.IsBroken ? Severity.Error : promise.IsBounded || promise.NoCaller ? Severity.Note : Severity.Warning;
            string message = $"{program.ShownName(promise.Function)}: {promise.Promise.Text} ({promise.Reason})";
            entries.Add(new SarifEntry(code, severity, message, filePath, pos.Line, pos.Column, title));
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            if (loop.Proved && !loop.IsBroken)
            {
                continue;
            }

            LinePosition pos = program.PositionAt(loop.Promise.Span.Start, loop.Promise.Span);
            string filePath = program.SourceAt(loop.Promise.Span).Path;
            string code = loop.IsBroken ? "AGNI3122" : "AGNI3123";
            string title = loop.IsBroken ? "Loop promise broken" : "Loop promise not proved";
            Severity severity = loop.IsBroken ? Severity.Error : Severity.Warning;
            string message = $"{program.ShownName(loop.Function)}: {loop.Promise.Text} ({loop.Reason})";
            entries.Add(new SarifEntry(code, severity, message, filePath, pos.Line, pos.Column, title));
        }

        foreach (AssertVerdict assert in report.InnerChecks)
        {
            if (assert.Proved && !assert.IsBroken)
            {
                continue;
            }

            LinePosition pos = program.PositionAt(assert.Check.Span.Start, assert.Check.Span);
            string filePath = program.SourceAt(assert.Check.Span).Path;
            string code = assert.Check.IsRangeFit
                ? (assert.IsBroken ? "AGNI3128" : "AGNI3129")
                : assert.Check.IsUnwrap ? (assert.IsBroken ? "AGNI3130" : "AGNI3131")
                : assert.Check.IsExitCode ? (assert.IsBroken ? "AGNI3133" : "AGNI3134")
                : (assert.IsBroken ? "AGNI3126" : "AGNI3127");
            string title = (assert.Check.IsRangeFit ? "Range fit check" : assert.Check.IsUnwrap ? "Unwrap" : assert.Check.IsExitCode ? "Exit code" : "Assert") + (assert.IsBroken ? " broken" : " not proved");
            Severity severity = assert.IsBroken ? Severity.Error : Severity.Warning;
            string message = $"{program.ShownName(assert.Function)}: {CheckText(assert.Check)} ({assert.Reason})";
            entries.Add(new SarifEntry(code, severity, message, filePath, pos.Line, pos.Column, title));
        }

        foreach (DotNetCallVerdict call in report.DotNetCalls)
        {
            LinePosition pos = program.PositionAt(call.Call.Span.Start, call.Call.Span);
            entries.Add(new SarifEntry("AGNI3132", Severity.Warning, $"{program.ShownName(call.Function)}: {call.Call.Target.FullMemberName} ({call.Reason})",
                program.SourceAt(call.Call.Span).Path, pos.Line, pos.Column, ".NET call may stop the program"));
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            if (overflow.Proved && !overflow.IsBroken && !overflow.IsBounded)
            {
                continue;
            }

            LinePosition pos = program.PositionAt(overflow.Operation.Span.Start, overflow.Operation.Span);
            string filePath = program.SourceAt(overflow.Operation.Span).Path;
            string code = overflow.IsBroken ? "AGNI3124" : "AGNI3125";
            string title = overflow.IsBroken ? "Arithmetic check broken" : "Arithmetic check not proved";
            Severity severity = overflow.IsBroken ? Severity.Error : overflow.IsBounded ? Severity.Note : Severity.Warning;
            string message = $"{program.ShownName(overflow.Function)}: '{OperationShown(overflow.Operation.Operation)}' ({overflow.Reason})";
            entries.Add(new SarifEntry(code, severity, message, filePath, pos.Line, pos.Column, title));
        }

        foreach (ProofStepVerdict step in report.ProofSteps)
        {
            if (step.Proved || step.Kind == ProofStepKind.Hole)
            {
                continue;
            }

            LinePosition pos = program.PositionAt(step.Span.Start, step.Span);
            string filePath = program.SourceAt(step.Span).Path;
            string message = $"{program.ShownName(step.Function)}: {step.Text} ({step.Reason})";
            entries.Add(new SarifEntry("AGNI3127", Severity.Warning, message, filePath, pos.Line, pos.Column, "Proof step not proved"));
        }

        return entries;
    }
}
