using System.Collections.Concurrent;
using Agni.CheckedText;
using Agni.Diagnostics;

namespace Agni.Semantics;

public sealed class ProjectLibrary
{
    private static readonly TimeSpan LongestSilence = TimeSpan.FromMinutes(2);

    private static readonly TimeSpan LongestGoodbye = TimeSpan.FromSeconds(5);

    private static readonly ConcurrentDictionary<string, Lazy<ProjectLibrary?>> Known = new(StringComparer.Ordinal);

    private readonly IProjectLibrary _library;
    private readonly IProjectCheck? _check;
    private readonly TimeSpan _silence;

    private ProjectLibrary(string package, IProjectLibrary library, IProjectCheck? check, TimeSpan silence, string section, string savedName, ApprovalWords approval)
    {
        Package = package;
        Section = section;
        SavedName = savedName;
        Approval = approval;
        _library = library;
        _check = check;
        _silence = silence;
    }

    public static IReadOnlyList<ProjectLibrary> All => [.. TextLibraries.TrustedNames.Select(Find).OfType<ProjectLibrary>()];

    public string Package { get; }

    public string Section { get; }

    public string SavedName { get; }

    public ApprovalWords Approval { get; }

    public static ProjectLibrary? Find(string package) =>
        TextLibraries.IsTrusted(package)
            ? Known.GetOrAdd(package, static name => new Lazy<ProjectLibrary?>(() =>
                TextLibraries.Guarded(() => TextLibraries.Load<IProjectLibrary>(name)) is { } library
                    ? From(name, library, TextLibraries.Guarded(() => TextLibraries.Load<IProjectCheck>(name)))
                    : null)).Value
            : null;

    public static ProjectLibrary? OfSection(string section) => All.FirstOrDefault(library => library.Section == section);

    public static ProjectLibrary? From(string package, IProjectLibrary library, IProjectCheck? check, TimeSpan? longestSilence = null) =>
        TextLibraries.Guarded(() => library is { Section: { Length: > 0 } section, SavedName: { Length: > 0 } saved, Approval: { Field.Length: > 0, Name.Length: > 0, ShortName.Length: > 0, Reads.Length: > 0, Changes.Length: > 0 } approval }
            && Path.GetFileName(saved) == saved
                ? new ProjectLibrary(package, library, check, longestSilence ?? LongestSilence, section, saved, approval)
                : null);

    public SettingsAnswer CheckSettings(SettingsQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return TextLibraries.Guarded(() => Sound(_library.CheckSettings(question), question.Settings.Count))
            ?? new SettingsAnswer(
                [new SettingProblem(DiagnosticCodes.ProjectFileLineNotUnderstood.Code, $"The library {Package} failed, so the settings under [{Section}] were not checked.", SettingPlace.Section, -1)],
                new Dictionary<string, string>());
    }

    public SettingProblem? CheckOutside(string name) =>
        TextLibraries.Guarded(() => _library.CheckOutside(name) is { Message: not null } problem && DiagnosticCodes.Find(problem.Code) is not null
            ? problem with { Message = TextLibraries.Shown(problem.Message) }
            : null);

    public string? ReadSaved(string saved) => TextLibraries.Guarded(() => _library.ReadSaved(saved));

    public string Caution(string text) =>
        TextLibraries.Guarded(() => TextLibraries.Shown(_library.Caution(text)))
            ?? $"Caution: the library {Package} failed, so it did not say whether this {Approval.ShortName} needs special care.";

    public async Task<ProjectAnswer> CheckAsync(ProjectQuestion question, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(question);
        if (_check is not { } check)
        {
            return Broken("has no part that checks a project");
        }

        using var ending = CancellationTokenSource.CreateLinkedTokenSource(stop);
        CancellationToken end = ending.Token;
        long heard = Environment.TickCount64;
        Task<ProjectAnswer> asked = Task.Factory.StartNew(
            () => check.CheckAsync(question, () => Volatile.Write(ref heard, Environment.TickCount64), end),
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).Unwrap();
        while (!asked.IsCompleted)
        {
            TimeSpan left = _silence - TimeSpan.FromMilliseconds(Environment.TickCount64 - Volatile.Read(ref heard));
            if (left <= TimeSpan.Zero)
            {
                await ending.CancelAsync().ConfigureAwait(false);
                return Broken("gave no sign for too long");
            }

            await Task.WhenAny(asked, Task.Delay(left + TimeSpan.FromMilliseconds(1), stop)).ConfigureAwait(false);
            if (stop.IsCancellationRequested)
            {
                await Task.WhenAny(asked, Task.Delay(LongestGoodbye, CancellationToken.None)).ConfigureAwait(false);
                stop.ThrowIfCancellationRequested();
            }
        }

        stop.ThrowIfCancellationRequested();
        return asked.IsCompletedSuccessfully && TextLibraries.Guarded(() => Sound(asked.Result, question.Texts.Count)) is { } answer ? answer : Broken("failed");
    }

    private static SettingsAnswer? Sound(SettingsAnswer? answer, int settings)
    {
        if (answer is not { Problems: { } problems, Values: { } values, Packages: { } packages })
        {
            return null;
        }

        SettingProblem[] found = [.. problems.Select(static problem => problem with { Message = TextLibraries.Shown(problem.Message) })];
        bool right = found.All(problem => DiagnosticCodes.Find(problem.Code) is not null
            && Enum.IsDefined(problem.Place) && (problem.Place == SettingPlace.Section || (problem.Setting >= 0 && problem.Setting < settings)));
        var kept = new Dictionary<string, string>(values, StringComparer.Ordinal);
        return right && kept.Values.All(static value => value is not null) && packages.All(static name => name is not null) && (found.Length > 0 || kept.Count > 0)
            ? answer with { Problems = found, Values = kept, Packages = [.. packages] }
            : null;
    }

    private ProjectAnswer? Sound(ProjectAnswer? answer, int texts)
    {
        if (answer is not { Problems: { } problems, Done: { } done, Setup: { } setup })
        {
            return null;
        }

        ProjectProblem[] found = [.. problems.Select(static problem => problem with { Message = problem.Message is { } message ? TextLibraries.Shown(message) : null })];
        bool right = found.All(problem => DiagnosticCodes.Find(problem.Code) is not null && problem.Text is null or >= 0 && (problem.Text ?? -1) < texts);
        return right && (found.Length > 0 || (answer.Saved is { } saved && _library.ReadSaved(saved) == saved))
            ? answer with
            {
                Problems = found,
                Saved = found.Length > 0 ? null : answer.Saved,
                Done = TextLibraries.Shown(done),
                Setup = [.. setup.Select(TextLibraries.Shown)],
                Advice = answer.Advice is { } advice ? TextLibraries.Shown(advice) : null,
            }
            : null;
    }

    private ProjectAnswer Broken(string what) =>
        new([new ProjectProblem(DiagnosticCodes.DatabaseCheckConnection.Code, $"The library {Package} {what}, so nothing was checked and nothing was saved.", null)], null, string.Empty);
}
