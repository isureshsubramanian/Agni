using System.ComponentModel;
using System.Globalization;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Lock;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;

namespace Agni.Cli;

public sealed record AssistOptions
{
    public const int MostRounds = 8;

    public const int MostReplyCharacters = 60_000;

    public static readonly TimeSpan DefaultTimeLimit = TimeSpan.FromSeconds(120);

    public int Rounds { get; init; } = MostRounds;

    public TimeSpan TimeLimit { get; init; } = DefaultTimeLimit;
}

public enum AssistStatus
{
    Done,
    RoundsUsedUp,
    LockRefused,
    ModelFailed,
    FileChanged,
}

public sealed record AssistRound(int Number, IReadOnlyList<string> Changes, IReadOnlyList<string> Problems, int? CheckErrors, string? VerifyCounts);

public sealed record AssistResult(
    AssistStatus Status,
    IReadOnlyList<AssistRound> Rounds,
    string Message,
    bool Written,
    string? ProposalPath,
    IReadOnlyList<Diagnostic> Reasons,
    IReadOnlyList<string> LockChanges,
    string Proposal)
{
    public int ExitCode => Status == AssistStatus.Done ? ExitCodes.Success : ExitCodes.Failures;

    public string StatusWord => Status switch
    {
        AssistStatus.Done => "done",
        AssistStatus.RoundsUsedUp => "rounds-used-up",
        AssistStatus.LockRefused => "lock-refused",
        AssistStatus.ModelFailed => "model-failed",
        _ => "file-changed",
    };
}

public static class AssistLoop
{
    public const string Purpose = "assist";

    public const string ReplyShape = "agni-items";

    public const string TaskLabel = "task: ";

    public const string RulesLabel = "reply rules: ";

    public const string FileLabel = "file ";

    public const string KitLabel = "kit SKILL.md:\n";

    public const string CheckLabel = "agni check --json of your last reply:\n";

    public const string VerifyLabel = "agni verify --json of your last reply:\n";

    public const string ProblemLabel = "problem with your last reply: ";

    public const string ApproveHint = "A person approves a promise change with agni contracts --approve.";

    public const string ProposalExtension = ".assist";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public static string Rules(string path) =>
        $"Reply with Agni code only: the whole new or changed functions, lemmas and records, and new type declarations with where rules for {ShownPaths.Slashes(path)}, "
        + "and nothing else (no other words, no code fences). A function with the name of an existing one replaces its body and its requires, ensures and decreases lines; "
        + "its first line (name, markers, parameters and result) must stay the same. A new name is added at the end of the file. Keep approved promises on existing functions. New promises on new functions and new type rules wait for human approval. Other files are not changed. "
        + $"A reply may have at most {MostReplyText} characters.";

    private static readonly string MostReplyText = AssistOptions.MostReplyCharacters.ToString("N0", CultureInfo.InvariantCulture);

    public static async Task<AssistResult> RunAsync(
        string path,
        string task,
        string skill,
        IModelConnection connection,
        AssistOptions options,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        ArgumentNullException.ThrowIfNull(task);
        ArgumentNullException.ThrowIfNull(skill);
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(options);
        if (options.Rounds is < 1 or > AssistOptions.MostRounds)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "agni assist takes 1 to 8 rounds.");
        }

        byte[] startBytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        string original = new SingleFileCommands.SourceInput(path, startBytes).Text;
        (SingleFileCommands.ProjectFound? project, _) = await SingleFileCommands.ProjectForAsync(path, cancellationToken).ConfigureAwait(false);
        if (project is { File.Kind: ProjectFileReader.LibraryKind } or { DatabaseSettings: not null })
        {
            ProjectTarget.UseProject(project.File, project.FullPath, project.ShownPath, project.Text, project.DatabaseSettings);
        }

        CheckedProgram start = await ProgramCommands.LoadAsync(path, original, cancellationToken).ConfigureAwait(false);
        string entryFull = Path.GetFullPath(path);
        string folder = Path.GetDirectoryName(entryFull) ?? ".";
        CheckedFile[] others = [.. ProgramCommands.InFileOrder(start)
            .Where(file => !string.Equals(Path.GetFullPath(file.Tree.File.Path), entryFull, StringComparison.Ordinal))];
        var elsewhere = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (CheckedFile file in others)
        {
            foreach (SyntaxNode item in file.Tree.Root.ChildNodes())
            {
                if (item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing) is { } name)
                {
                    elsewhere.TryAdd(file.Tree.TextOf(name), ShownPaths.Relative(folder, file.Tree.File.Path));
                }
            }
        }

        (Dictionary<string, ContractSheet> before, IReadOnlyList<string> brokenBefore) = await SheetsAsync(start, cancellationToken).ConfigureAwait(false);
        SyntaxTree originalTree = Parser.Parse(new SourceFile(path, original));
        string current = original;
        IReadOnlyList<string> feedback = [];
        var rounds = new List<AssistRound>();
        for (int number = 1; number <= options.Rounds; number++)
        {
            var request = new ModelRequest(Purpose, Texts(path, task, skill, current, others, folder, feedback), ReplyShape);
            (string? reply, string? failure) = await AskAsync(connection, request, options.TimeLimit, cancellationToken).ConfigureAwait(false);
            if (failure is not null)
            {
                rounds.Add(new AssistRound(number, [], [failure], null, null));
                return Stopped(AssistStatus.ModelFailed, rounds,
                    $"{DiagnosticCodes.AssistModelFailed.Code}: the model connection failed in round {Count(number)}; nothing more was sent and {ShownPaths.Slashes(path)} was not changed.", current);
            }

            if (reply!.Length > AssistOptions.MostReplyCharacters)
            {
                string tooLong = $"{DiagnosticCodes.AssistReplyTooLong.Code}: the reply exceeds the limit of {MostReplyText} characters, so it was not read.";
                rounds.Add(new AssistRound(number, [], [tooLong], null, null));
                feedback = [ProblemLabel + tooLong];
                continue;
            }

            AssistPlacement placement = AssistPlacement.Apply(path, current, reply, elsewhere, original);
            if (!placement.Placed)
            {
                rounds.Add(new AssistRound(number, [], [placement.Problem!], null, null));
                feedback = [ProblemLabel + placement.Problem];
                continue;
            }

            current = placement.Text!;
            CheckedProgram checkedProgram = await ProgramCommands.LoadAsync(path, current, cancellationToken).ConfigureAwait(false);
            Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
            CoreProgram? program = checkedProgram.HasErrors ? null
                : await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
            IReadOnlyList<string> problems = program is null
                ? []
                : await DeepWork.RunAsync(() => CodeGenerator.CheckProgram(program, allowLibrary: true), cancellationToken).ConfigureAwait(false);
            int errors = diagnostics.Count(static d => d.Severity == Severity.Error) + problems.Count;
            string checkJson = await CheckJsonAsync(path, diagnostics, problems, errors, cancellationToken).ConfigureAwait(false);
            if (errors > 0 || program is null)
            {
                rounds.Add(new AssistRound(number, placement.Changes, [], errors, null));
                feedback = [CheckLabel + checkJson];
                continue;
            }

            VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
            string counts = VerifyCommand.Counts(report);
            List<string> newlyBroken = NewlyBroken(brokenBefore, BrokenPlaces(report));
            if (newlyBroken.Count > 0)
            {
                string verifyJson = await VerifyJsonAsync(path, checkedProgram, diagnostics, program, report, cancellationToken).ConfigureAwait(false);
                rounds.Add(new AssistRound(number, placement.Changes,
                    [$"agni verify found Broken what was not Broken before ({string.Join("; ", newlyBroken)}); the verify answer with the inputs that break it was sent back."], 0, counts));
                feedback = [CheckLabel + checkJson, VerifyLabel + verifyJson];
                continue;
            }

            rounds.Add(new AssistRound(number, placement.Changes, [], 0, counts));
            (IReadOnlyList<Diagnostic> reasons, IReadOnlyList<string> lockChanges, BaselineUpdate? update) =
                await GuardAsync(checkedProgram, program, report, before, originalTree, entryFull, cancellationToken).ConfigureAwait(false);
            if (reasons.Count > 0)
            {
                string proposal = await SaveProposalAsync(path, current, cancellationToken).ConfigureAwait(false);
                return new AssistResult(AssistStatus.LockRefused, rounds,
                    $"{DiagnosticCodes.AssistStoppedByLock.Code}: the approval lock refused the proposed code, so {ShownPaths.Slashes(path)} was not changed; "
                    + $"the proposal was saved as {ShownPaths.Slashes(proposal)}. {ApproveHint}",
                    false, proposal, reasons, lockChanges, current);
            }

            byte[] nowBytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            if (!nowBytes.AsSpan().SequenceEqual(startBytes)
                || (update is not null && !await BaselineMatchesAsync(update, cancellationToken).ConfigureAwait(false)))
            {
                return await ChangedAsync(path, nowBytes.AsSpan().SequenceEqual(startBytes) ? update!.Path : path, current, rounds, cancellationToken)
                    .ConfigureAwait(false);
            }

            bool changed = !string.Equals(current, original, StringComparison.Ordinal);
            if (changed)
            {
                try
                {
                    await WriteAcceptedAsync(path, startBytes, current, update, cancellationToken).ConfigureAwait(false);
                }
                catch (SavedTestBodies.SourceChangedException exception)
                {
                    return await ChangedAsync(path, exception.Path, current, rounds, cancellationToken).ConfigureAwait(false);
                }
            }

            string done = changed
                ? $"Done in {Count(number)} {(number == 1 ? "round" : "rounds")}: wrote {path}."
                    + (update is null ? string.Empty : $" Promises were {AssistReviewItem.Status}.")
                : $"Done in {Count(number)} {(number == 1 ? "round" : "rounds")}: the reply gives the same file, so {path} is unchanged.";
            return new AssistResult(AssistStatus.Done, rounds, done, changed, null, [], [], current);
        }

        return Stopped(AssistStatus.RoundsUsedUp, rounds,
            $"{DiagnosticCodes.AssistRoundsUsedUp.Code}: all {Count(options.Rounds)} {(options.Rounds == 1 ? "round" : "rounds")} ended with a problem, so {ShownPaths.Slashes(path)} was not changed.", current);
    }

    private static AssistResult Stopped(AssistStatus status, IReadOnlyList<AssistRound> rounds, string message, string current) =>
        new(status, rounds, message, false, null, [], [], current);

    private static string Count(int number) => number.ToString(CultureInfo.InvariantCulture);

    private static List<string> Texts(
        string path, string task, string skill, string current, IReadOnlyList<CheckedFile> others, string folder, IReadOnlyList<string> feedback)
    {
        var texts = new List<string>
        {
            TaskLabel + task,
            RulesLabel + Rules(path),
            FileLabel + ShownPaths.Slashes(path) + " (the file to change):\n" + current,
        };
        foreach (CheckedFile file in others)
        {
            texts.Add(FileLabel + ShownPaths.Relative(folder, file.Tree.File.Path) + " (used by it; not changed):\n" + file.Tree.File.Text);
        }

        texts.Add(KitLabel + skill);
        texts.AddRange(feedback);
        return texts;
    }

    private static async Task<(string? Reply, string? Failure)> AskAsync(
        IModelConnection connection, ModelRequest request, TimeSpan timeLimit, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var timeout = new CancellationTokenSource(timeLimit);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        string seconds = timeLimit.TotalSeconds >= 1
            ? ((int)timeLimit.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " seconds"
            : ((int)Math.Max(1, timeLimit.TotalMilliseconds)).ToString(CultureInfo.InvariantCulture) + " ms";
        try
        {
            string reply = await connection.AskAsync(request, linked.Token).ConfigureAwait(false);
            return (reply ?? string.Empty, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, $"{DiagnosticCodes.AssistModelFailed.Code}: model connection '{connection.Name}' went over its time limit of {seconds}.");
        }
        catch (ModelConnectionException failure) when (!cancellationToken.IsCancellationRequested)
        {
            return (null, $"{DiagnosticCodes.AssistModelFailed.Code}: {failure.Message}");
        }
        catch (Exception failure) when (!cancellationToken.IsCancellationRequested && failure is IOException or InvalidOperationException or Win32Exception)
        {
            return (null, $"{DiagnosticCodes.AssistModelFailed.Code}: model connection '{connection.Name}' failed.");
        }
    }

    public static IReadOnlyList<string> BrokenPlaces(VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return
        [
            .. report.Promises.Where(static p => p.IsBroken).Select(static p => $"promise of {p.Function}: {p.Promise.Text}"),
            .. report.Overflows.Where(static o => o.IsBroken).Select(static o => $"arithmetic check in {o.Function}"),
            .. report.Asserts.Where(static a => a.IsBroken).Select(static a => $"assert in {a.Function}"),
            .. report.Unwraps.Where(static a => a.IsBroken).Select(static a => $"{a.Check.Description} in {a.Function}"),
            .. report.ExitCodes.Where(static a => a.IsBroken).Select(static a => $"exit code of {a.Function}"),
            .. report.Loops.Where(static l => l.IsBroken).Select(static l => $"loop line in {l.Function}"),
            .. report.RangeFits.Where(static a => a.IsBroken).Select(static a => $"range fit for {a.Check.Promiser} where {a.Check.Description} in {a.Function}"),
            .. report.Keepers.Where(static k => k.IsBroken).Select(static k => $"keeper rule in {k.Function}"),
        ];
    }

    private static List<string> NewlyBroken(IReadOnlyList<string> before, IReadOnlyList<string> now)
    {
        var left = before.GroupBy(static b => b, StringComparer.Ordinal).ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.Ordinal);
        var found = new List<string>();
        foreach (string place in now)
        {
            if (left.TryGetValue(place, out int count) && count > 0)
            {
                left[place] = count - 1;
            }
            else
            {
                found.Add(place);
            }
        }

        return found;
    }

    private static async Task<(Dictionary<string, ContractSheet> Sheets, IReadOnlyList<string> Broken)> SheetsAsync(CheckedProgram start, CancellationToken cancellationToken)
    {
        var sheets = new Dictionary<string, ContractSheet>(StringComparer.Ordinal);
        if (start.HasErrors)
        {
            foreach (CheckedFile file in start.Files.Values)
            {
                sheets[Path.GetFullPath(file.Tree.File.Path)] = SheetBuilder.Build(file.Tree);
            }

            return (sheets, []);
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(start), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
        foreach (CheckedFile file in start.Files.Values)
        {
            sheets[Path.GetFullPath(file.Tree.File.Path)] = ContractsCommand.Sheet(start, file, program, report);
        }

        return (sheets, BrokenPlaces(report));
    }

    private sealed record BaselineUpdate(string Path, string? Previous, string Next);

    private static async Task<(IReadOnlyList<Diagnostic> Reasons, IReadOnlyList<string> Changes, BaselineUpdate? Update)> GuardAsync(
        CheckedProgram checkedProgram, CoreProgram program, VerificationReport report, Dictionary<string, ContractSheet> before,
        SyntaxTree original, string entryFull, CancellationToken cancellationToken)
    {
        var reasons = new List<Diagnostic>();
        var changes = new List<string>();
        BaselineUpdate? update = null;
        foreach (CheckedFile file in ProgramCommands.InFileOrder(checkedProgram))
        {
            ContractSheet after = ContractsCommand.Sheet(checkedProgram, file, program, report);
            ContractSheet earlier = before.GetValueOrDefault(Path.GetFullPath(file.Tree.File.Path)) ?? SheetBuilder.Build(file.Tree);
            string baselinePath = Baseline.PathFor(file.Tree.File.Path);
            Baseline? baseline = null;
            string? baselineText = null;
            if (ApprovalLock.BaselineMayExist(baselinePath))
            {
                IReadOnlyList<string> problems;
                try
                {
                    baselineText = await File.ReadAllTextAsync(baselinePath, cancellationToken).ConfigureAwait(false);
                    (baseline, problems) = Baseline.Read(baselineText);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    problems = [exception.Message];
                }

                if (baseline is null)
                {
                    reasons.Add(new Diagnostic(
                        DiagnosticCodes.BaselineUnreadable.Code,
                        Severity.Error,
                        $"The baseline {Path.GetFileName(baselinePath)} cannot be used: {string.Join("; ", problems)}. Nothing is approved until a person restores it.",
                        new SourceLocation(file.Tree.File, new TextSpan(0, 0))));
                    continue;
                }
            }

            ContractSheet comparison = after;
            if (Path.GetFullPath(file.Tree.File.Path) == entryFull)
            {
                IReadOnlyList<AssistReviewItem> pending;
                (comparison, pending) = AssistReview.Collect(original, file, after, baseline);
                if (pending.Count > 0)
                {
                    update = new BaselineUpdate(baselinePath, baselineText, AssistReview.BaselineWithPending(baselineText, pending));
                }
            }

            LockGuardResult result = LockGuard.Check(earlier, comparison, file.Tree.File, baseline);
            reasons.AddRange(result.Reasons);
            changes.AddRange(result.Changes);
        }

        return (reasons, changes, update);
    }

    private static async Task<bool> BaselineMatchesAsync(BaselineUpdate update, CancellationToken cancellationToken)
    {
        if (!ApprovalLock.BaselineMayExist(update.Path))
        {
            return update.Previous is null;
        }

        return update.Previous is not null
            && string.Equals(await File.ReadAllTextAsync(update.Path, cancellationToken).ConfigureAwait(false), update.Previous, StringComparison.Ordinal);
    }

    private static async Task WriteAcceptedAsync(string path, byte[] startBytes, string text, BaselineUpdate? update, CancellationToken cancellationToken)
    {
        using SourceWriteLock held = await SourceWriteLock.TakeAsync(path, cancellationToken).ConfigureAwait(false);
        byte[] bytes = Utf8NoMark.GetBytes(text);
        if (update is null)
        {
            await SavedTestBodies.ReplaceLockedAsync(held, startBytes, bytes, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!await BaselineMatchesAsync(update, cancellationToken).ConfigureAwait(false))
        {
            throw new SavedTestBodies.SourceChangedException(update.Path);
        }

        await WriteAtomicallyAsync(update.Path, update.Next, cancellationToken, overwrite: update.Previous is not null).ConfigureAwait(false);
        try
        {
            await SavedTestBodies.ReplaceLockedAsync(held, startBytes, bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            if (string.Equals(await File.ReadAllTextAsync(update.Path, CancellationToken.None).ConfigureAwait(false), update.Next, StringComparison.Ordinal))
            {
                if (update.Previous is null)
                {
                    File.Delete(update.Path);
                }
                else
                {
                    await WriteAtomicallyAsync(update.Path, update.Previous, CancellationToken.None).ConfigureAwait(false);
                }
            }

            throw;
        }
    }

    private static async Task<string> CheckJsonAsync(string path, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> problems, int errors, CancellationToken cancellationToken)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await SingleFileCommands.WriteJsonAsync(writer, "check", path, errors > 0 ? "errors" : "checked", errors > 0 ? ExitCodes.Failures : ExitCodes.Success,
            diagnostics, problems, static _ => { }, cancellationToken).ConfigureAwait(false);
        return writer.ToString().TrimEnd();
    }

    private static async Task<string> VerifyJsonAsync(
        string path, CheckedProgram checkedProgram, IReadOnlyList<Diagnostic> diagnostics, CoreProgram program, VerificationReport report, CancellationToken cancellationToken)
    {
        IReadOnlyList<HoleView> holes = ProgramCommands.Holes(checkedProgram, program);
        bool broken = report.Results.Any(static result => result.Counterexample is not null) || report.Loops.Any(static loop => loop.IsBroken);
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        await SingleFileCommands.WriteJsonAsync(writer, "verify", path, "verified", broken ? ExitCodes.Failures : ExitCodes.Success, diagnostics, [], w =>
        {
            IReadOnlyList<EndlessFunction> endless = Termination.MayNotFinish(program, report.OnlyFunctions, cancellationToken);
            w.WriteBoolean("allProved", report.AllProved && endless.Count == 0);
            VerifyCommand.WriteEndless(w, program, endless);
            VerifyCommand.WriteJson(w, program, report, null);
            ProofOutput.WriteJson(w, program, report, holes);
        }, cancellationToken).ConfigureAwait(false);
        return writer.ToString().TrimEnd();
    }

    public static async Task<string?> RemoveOldProposalAsync(string path, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        string proposal = path + ProposalExtension;
        if (!File.Exists(proposal))
        {
            return null;
        }

        string shown = ShownPaths.Slashes(proposal);
        string notWritten = $"The old {shown} does not look like a proposal agni assist wrote (Agni code in UTF-8 without a byte order mark), and assist would overwrite it. Move it away, then run assist again.";
        try
        {
            byte[] bytes = await File.ReadAllBytesAsync(proposal, cancellationToken).ConfigureAwait(false);
            bool marked = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            SyntaxTree tree = Parser.Parse(new SourceFile(path, Utf8NoMark.GetString(bytes)));
            if (marked || bytes.Length == 0 || tree.Diagnostics.Any(static d => d.Severity == Severity.Error)
                || tree.Root.ChildNodes().Any(static n => n.Kind == SyntaxKind.SkippedTokens))
            {
                return notWritten;
            }

            File.Delete(proposal);
            return null;
        }
        catch (DecoderFallbackException)
        {
            return notWritten;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The old {shown} could not be removed ({exception.Message}). Move it away, then run assist again.";
        }
    }

    private static async Task<AssistResult> ChangedAsync(
        string path, string changedPath, string text, IReadOnlyList<AssistRound> rounds, CancellationToken cancellationToken)
    {
        string proposal = await SaveProposalAsync(path, text, cancellationToken).ConfigureAwait(false);
        return new AssistResult(AssistStatus.FileChanged, rounds,
            $"{DiagnosticCodes.AssistFileChanged.Code}: {ShownPaths.Slashes(changedPath)} changed on disk while agni assist ran, so {ShownPaths.Slashes(path)} was not overwritten; the proposal was saved as {ShownPaths.Slashes(proposal)}.",
            false, proposal, [], [], text);
    }

    private static async Task<string> SaveProposalAsync(string path, string text, CancellationToken cancellationToken)
    {
        string proposal = path + ProposalExtension;
        await WriteAtomicallyAsync(proposal, text, cancellationToken).ConfigureAwait(false);
        return proposal;
    }

    private static async Task WriteAtomicallyAsync(string path, string text, CancellationToken cancellationToken, bool overwrite = true)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, text, Utf8NoMark, cancellationToken).ConfigureAwait(false);
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}
