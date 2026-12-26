using System.Text.Json;
using Agni.Cache;
using Agni.Cli;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed record Finding(string Path, TextSpan Span, string? Code, Severity Severity, string Message, IReadOnlyList<SuggestedFix> Fixes)
{
    public object ToMessage(SourceFile file) => new
    {
        range = Places.Of(file, Span),
        severity = Severity switch { Severity.Error => 1, Severity.Warning => 2, _ => 3 },
        code = Code,
        source = "agni",
        message = Message,
    };

    public static Finding From(Diagnostic diagnostic) => new(
        diagnostic.Location.File.Path, diagnostic.Location.Span, diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.Fixes);
}

internal sealed record Verdict(string Path, int Start, string Word, string Reason, string BrokenCode, string What)
{
    public int Rank => Word switch { Broken => 0, NotSure => 1, "Bounded" => 2, NoCaller => 3, _ => 4 };

    public const string Broken = "Broken";

    public const string NotSure = "not sure";

    public const string NoCaller = "no caller yet";

    public const string Proved = "Proved";
}

internal sealed record FullResult(string Summary, bool Ok, bool AllProved, IReadOnlyList<Verdict> Verdicts, IReadOnlyList<Finding> Findings);

internal static class Verdicts
{
    private static readonly (string Property, string BrokenCode)[] Lists =
    [
        ("promises", "AGNI3120"), ("loops", "AGNI3122"), ("arithmetic", "AGNI3124"), ("asserts", "AGNI3126"), ("rangeFits", "AGNI3128"), ("unwraps", "AGNI3130"), ("exitCodes", "AGNI3133"), ("keepers", "AGNI3120"),
    ];

    public static async Task<IReadOnlyList<Verdict>> QuickAsync(Analysis analysis, CancellationToken cancellationToken)
    {
        if (analysis.Program is not { HasErrors: false } checkedProgram || analysis.UsesPackages)
        {
            return [];
        }

        string path = analysis.Document.Path;
        bool library = await IsLibraryAsync(path, cancellationToken).ConfigureAwait(false);
        CoreProgram program = await DeepWork.RunAsync(() => CoreLowering.LowerProgram(checkedProgram, cancellationToken), cancellationToken).ConfigureAwait(false);
        if (library)
        {
            program = program with { AllowInterfaceEnsures = false };
        }

        var store = new FolderCertificateStore(ProofCache.FolderFor(path));
        VerificationReport report = await Counterexamples.VerifyAsync(
            program, new VerifyOptions { CertificateStore = store }, runMain: false, new ReplayRuns(), null, null, cancellationToken).ConfigureAwait(false);
        store.Trim(FolderCertificateStore.DefaultMaxBytes);

        Verdict Make(TextSpan span, bool proved, Counterexample? broken, bool noCaller, string reason, string code, string what) => new(
            program.SourceAt(span).Path, program.LocalOffset(span.Start, span),
            broken is not null ? Verdict.Broken : noCaller ? Verdict.NoCaller : proved ? Verdict.Proved : Verdict.NotSure, Reason(reason, broken?.Stop), code, what);

        return [
            .. report.Promises.Select(p => Make(p.Promise.Span, p.Proved, p.Counterexample, p.NoCaller, p.Reason, "AGNI3120", p.Promise.Text)),
            .. report.Loops.Select(l => Make(l.Promise.Span, l.Proved, l.Counterexample, false, l.Reason, "AGNI3122", l.Promise.Text)),
            .. report.Overflows.Select(o => Make(o.Operation.Span, o.Proved, o.Counterexample, false, o.Reason, "AGNI3124", "This arithmetic")),
            .. report.Asserts.Select(a => Make(a.Check.Span, a.Proved, a.Counterexample, false, a.Reason, "AGNI3126", "assert " + a.Check.Description)),
            .. report.RangeFits.Select(a => Make(a.Check.Span, a.Proved, a.Counterexample, false, a.Reason, "AGNI3128", "The value fits " + a.Check.Promiser)),
            .. report.Unwraps.Select(a => Make(a.Check.Span, a.Proved, a.Counterexample, false, a.Reason, "AGNI3130", a.Check.Description)),
            .. report.ExitCodes.Select(a => Make(a.Check.Span, a.Proved, a.Counterexample, false, a.Reason, "AGNI3133", a.Check.Description)),
            .. report.DotNetCalls.Select(c => Make(c.Call.Span, false, null, false, c.Reason, "AGNI3132", ".NET call " + c.Call.Target.FullMemberName)),
            .. report.Keepers.Select(k => Make(k.Check.Span, k.Proved, k.Counterexample, false, k.Reason, "AGNI3120", k.Shown)),
        ];
    }

    public static async Task<IReadOnlyList<Finding>> CheckAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        using JsonDocument? answer = await AgniCommand.RunAsync("check", document.Path, cancellationToken).ConfigureAwait(false);
        return answer is null ? [] : await FindingsAsync(answer.RootElement, document, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<FullResult> FullAsync(OpenDocument document, CancellationToken cancellationToken)
    {
        using JsonDocument? answer = await AgniCommand.RunAsync("verify", document.Path, cancellationToken).ConfigureAwait(false);
        if (answer is null)
        {
            return new FullResult("agni verify gave no answer.", false, false, [], []);
        }

        JsonElement root = answer.RootElement;
        IReadOnlyList<Finding> findings = await FindingsAsync(root, document, cancellationToken).ConfigureAwait(false);
        if (!root.TryGetProperty("summary", out JsonElement summary))
        {
            return new FullResult("Promises are proved once the file has no errors.", false, false, [], findings);
        }

        var sources = new Dictionary<string, SourceFile?>(Places.Paths) { [document.Path] = document.File };
        var verdicts = new List<Verdict>();
        foreach ((string property, string code) in Lists)
        {
            if (!root.TryGetProperty(property, out JsonElement list))
            {
                continue;
            }

            foreach (JsonElement item in list.EnumerateArray())
            {
                if (await SourceAsync(sources, document, Text(item, "file"), cancellationToken).ConfigureAwait(false) is not { } source
                    || !source.TryGetOffset(new LinePosition(item.GetProperty("line").GetInt32(), item.GetProperty("column").GetInt32()), out int offset))
                {
                    continue;
                }

                string? stop = item.TryGetProperty("counterexample", out JsonElement broken) ? Text(broken, "stop") : null;
                string what = property == "arithmetic" ? "This arithmetic" : property == "rangeFits" ? "The value fits " + Text(item, "type")
                    : property == "asserts" ? "assert " + Text(item, "text") : Text(item, "text");
                verdicts.Add(new Verdict(source.Path, offset, Text(item, "verdict"), Reason(Text(item, "reason"), stop), code, what));
            }
        }

        return new FullResult(summary.GetString() ?? string.Empty, root.GetProperty("ok").GetBoolean(), root.GetProperty("allProved").GetBoolean(), verdicts, findings);
    }

    public static IReadOnlyList<Finding> BrokenIn(IEnumerable<Verdict> verdicts, FileIndex index)
    {
        var findings = new List<Finding>();
        foreach (Verdict verdict in verdicts.Where(static verdict => verdict.Word == Verdict.Broken).DistinctBy(static verdict => (verdict.Start, verdict.BrokenCode)))
        {
            if (Places.Same(verdict.Path, index.Source.Path) && verdict.Start < index.Source.Text.Length)
            {
                TextSpan span = PromiseAt(index, verdict.Start)?.Span ?? index.TokenAt(verdict.Start)?.Span ?? new TextSpan(verdict.Start, 0);
                findings.Add(new Finding(verdict.Path, span, verdict.BrokenCode, Severity.Error, verdict.What + " is broken: " + verdict.Reason, []));
            }
        }

        return findings;
    }

    public static IReadOnlyList<object> Hints(IEnumerable<Verdict> verdicts, FileIndex index, TextSpan range)
    {
        var hints = new List<object>();
        foreach (IGrouping<int, Verdict> group in verdicts.Where(verdict => Places.Same(verdict.Path, index.Source.Path)).GroupBy(static verdict => verdict.Start))
        {
            if (PromiseAt(index, group.Key) is not { } node || node.Span.End < range.Start || node.Span.Start > range.End)
            {
                continue;
            }

            Verdict shown = group.MinBy(static verdict => verdict.Rank)!;
            string mark = shown.Word switch { Verdict.Proved => "\u2713 ", Verdict.Broken => "\u2717 ", Verdict.NotSure => "? ", _ => string.Empty };
            hints.Add(new
            {
                position = Places.At(index.Source, node.Span.End),
                label = mark + shown.Word,
                tooltip = shown.Word == Verdict.Proved ? ProvedText(node) : shown.Reason,
                paddingLeft = true,
            });
        }

        return hints;
    }

    private static string ProvedText(SyntaxNode node) => node.Kind != SyntaxKind.Promise ? "Proved: this always holds."
        : node.FirstToken.Kind == TokenKind.RequiresKeyword ? "Proved: every call in this program follows this rule."
        : "Proved: true for every possible input.";

    private static SyntaxNode? PromiseAt(FileIndex index, int offset) => index.Nodes.FirstOrDefault(node => node.Span.Start == offset
        && node.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise or SyntaxKind.AssertStatement or SyntaxKind.KeeperInvariant);

    private static string Reason(string reason, string? stop) => stop is null ? reason : reason + "\n" + stop;

    private static async Task<bool> IsLibraryAsync(string path, CancellationToken cancellationToken)
    {
        if (ProjectFileReader.Find(path) is not { } project)
        {
            return false;
        }

        byte[] bytes = await File.ReadAllBytesAsync(project, cancellationToken).ConfigureAwait(false);
        return ProjectFileReader.Read(project, bytes).Project?.Kind == ProjectFileReader.LibraryKind;
    }

    private static async Task<IReadOnlyList<Finding>> FindingsAsync(JsonElement root, OpenDocument document, CancellationToken cancellationToken)
    {
        var findings = new List<Finding>();
        var sources = new Dictionary<string, SourceFile?>(Places.Paths) { [document.Path] = document.File };
        if (root.TryGetProperty("diagnostics", out JsonElement diagnostics))
        {
            foreach (JsonElement item in diagnostics.EnumerateArray())
            {
                Severity severity = Text(item, "severity") switch { "error" => Severity.Error, "warning" => Severity.Warning, _ => Severity.Note };
                SourceFile? source = await SourceAsync(sources, document, Text(item, "file"), cancellationToken).ConfigureAwait(false);
                TextSpan span = source is null ? default : SpanIn(item, source) ?? default;
                IReadOnlyList<SuggestedFix> fixes = await FixesAsync(item, sources, document, cancellationToken).ConfigureAwait(false);
                findings.Add(new Finding((source ?? document.File).Path, span, Text(item, "code"), severity, Text(item, "message"), fixes));
            }
        }

        if (root.TryGetProperty("problems", out JsonElement problems))
        {
            findings.AddRange(problems.EnumerateArray().Select(problem => new Finding(document.Path, new TextSpan(0, 0), null, Severity.Error, problem.GetString() ?? string.Empty, [])));
        }

        return findings;
    }

    private static async Task<IReadOnlyList<SuggestedFix>> FixesAsync(
        JsonElement diagnostic, Dictionary<string, SourceFile?> sources, OpenDocument document, CancellationToken cancellationToken)
    {
        if (!diagnostic.TryGetProperty("fixes", out JsonElement written) || written.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var fixes = new List<SuggestedFix>();
        foreach (JsonElement fix in written.EnumerateArray())
        {
            var edits = new List<TextEdit>();
            JsonElement[] wanted = fix.TryGetProperty("edits", out JsonElement list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray()] : [];
            foreach (JsonElement edit in wanted)
            {
                if (await SourceAsync(sources, document, Text(edit, "file"), cancellationToken).ConfigureAwait(false) is { } source && SpanIn(edit, source) is { } span)
                {
                    edits.Add(new TextEdit(new SourceLocation(source, span), Text(edit, "replacement")));
                }
            }

            if (edits.Count > 0 && edits.Count == wanted.Length)
            {
                fixes.Add(new SuggestedFix(Text(fix, "title"), edits, fix.TryGetProperty("machineSafe", out JsonElement safe) && safe.ValueKind == JsonValueKind.True));
            }
        }

        return fixes;
    }

    private static TextSpan? SpanIn(JsonElement item, SourceFile source) =>
        item.TryGetProperty("offset", out JsonElement start) && start.TryGetInt32(out int offset) && offset >= 0
        && item.TryGetProperty("length", out JsonElement size) && size.TryGetInt32(out int length) && length >= 0 && offset <= source.Text.Length - length
            ? new TextSpan(offset, length) : null;

    private static async Task<SourceFile?> SourceAsync(Dictionary<string, SourceFile?> sources, OpenDocument document, string shown, CancellationToken cancellationToken)
    {
        string folder = Path.GetDirectoryName(document.Path)!;
        string[] candidates = [Path.GetFullPath(shown, ShownPaths.ProjectFolder(document.Path)), Path.GetFullPath(shown, folder)];
        if (candidates.FirstOrDefault(File.Exists) is not { } path)
        {
            return null;
        }

        if (!sources.TryGetValue(path, out SourceFile? source))
        {
            source = new SourceFile(path, await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            sources.Add(path, source);
        }

        return source;
    }

    private static string Text(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
}
