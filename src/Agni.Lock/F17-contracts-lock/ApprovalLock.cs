using System.Globalization;
using System.Text.Json;
using Agni.Syntax;
using Agni.Diagnostics;
using Agni.SpecQuality;

namespace Agni.Lock;

public static class ApprovalLock
{
    public static Dictionary<string, QualityRecord> CurrentQuality(ContractSheet sheet, Baseline? baseline)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var current = new Dictionary<string, QualityRecord>(StringComparer.Ordinal);
        foreach (SheetFunction function in sheet.Functions)
        {
            if (baseline?.Quality.GetValueOrDefault(function.Name) is { } record && record.IsCurrent(function))
            {
                current.Add(function.Name, record);
            }
        }

        return current;
    }

    public static (DiagnosticCodeInfo Code, string Message, string Function)? QualityRefusal(
        Baseline? baseline, IReadOnlyDictionary<string, QualityRecord> quality, string? reviewer, Func<string, string?> currentOpinionFingerprint)
    {
        ArgumentNullException.ThrowIfNull(quality);
        ArgumentNullException.ThrowIfNull(currentOpinionFingerprint);
        foreach (string function in baseline?.Important ?? [])
        {
            QualityRecord? record = quality.GetValueOrDefault(function);
            bool checksRun = record?.ChecksRun == true;
            bool hasOpinion = record?.HasCurrentSecondOpinion(currentOpinionFingerprint(function)) == true;
            if (record is null || !checksRun || !hasOpinion)
            {
                string missing = checksRun ? "a usable second opinion"
                    : hasOpinion ? "specification checks" : "specification checks and a second opinion";
                return (DiagnosticCodes.ApprovalQualityRequired,
                    $"{function} needs {missing} for its current promise before approval.", function);
            }

            if (record.Findings.Count > 0 && (reviewer is null || !record.ReviewerSawAll(reviewer)
                || !record.Findings.Values.First().Any(name => name != reviewer && record.ReviewerSawAll(name))))
            {
                string ids = string.Join(", ", record.Findings.Keys);
                return (DiagnosticCodes.ApprovalFindingsUnseen,
                    $"Two different approvers must each mark every finding for {function} as seen. Use --approve --by <name> --seen <finding id>[,<finding id>...] or --seen all. Findings: {ids}.", function);
            }
        }

        return null;
    }

    public static IReadOnlyList<Diagnostic> OrphanedBaselines(SourceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        string directory = Path.GetDirectoryName(Path.GetFullPath(file.Path))!;
        var diagnostics = new List<Diagnostic>();
        foreach (string path in Directory.EnumerateFiles(directory).Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = Path.GetFileName(path);
            if (!name.EndsWith(Baseline.Extension, StringComparison.Ordinal) || name.Length == Baseline.Extension.Length)
            {
                continue;
            }

            string source = name[..^Baseline.Extension.Length] + ".agni";
            string sourcePath = Path.Combine(directory, source);
            var info = new FileInfo(sourcePath);
            if (info.Exists || info.LinkTarget is not null)
            {
                continue;
            }

            if (IsUnrelatedFile(path))
            {
                continue;
            }

            diagnostics.Add(new Diagnostic(DiagnosticCodes.BaselineWithoutSource.Code, Severity.Error,
                $"Approvals for {source} are in {name}, but {source} is gone. Rename or remove the approvals too.",
                Start(file)) { HasPosition = false });
        }

        return diagnostics;
    }

    private static bool IsUnrelatedFile(string path)
    {
        try
        {
            return Baseline.IsUnrelated(File.ReadAllText(path, new System.Text.UTF8Encoding(false, true)));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            return false;
        }
    }

    public static bool BaselineMayExist(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(ContractSheet sheet, SourceFile file, CancellationToken cancellationToken, bool includeWarnings = false)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(file);
        IReadOnlyList<string> paths = Baseline.PathsFor(file.Path);
        var diagnostics = new List<Diagnostic>();
        foreach (string path in paths.Where(BaselineMayExist))
        {
            string name = BaselineName(path, paths.Count > 1);
            (Baseline? baseline, _, Diagnostic? error) = await ReadAsync(file, path, name, cancellationToken).ConfigureAwait(false);
            if (error is not null)
            {
                diagnostics.Add(error);
            }
            else if (baseline is not null)
            {
                IReadOnlyList<Diagnostic> compared = await DeepWork.RunAsync(() =>
                    Compare(sheet, baseline, file, name, includeWarnings), cancellationToken).ConfigureAwait(false);
                diagnostics.AddRange(paths.Count == 1 ? compared : compared.Select(d =>
                    d.Code == DiagnosticCodes.BaselineUnreadable.Code ? d : new Diagnostic(d.Code, d.Severity,
                        $"{d.Message} Approval file: {name}.", d.Location, d.Related, d.Fixes) { HasPosition = d.HasPosition }));
            }
        }

        return diagnostics;
    }

    public static string BaselineName(string path, bool linked) =>
        linked ? ShownPaths.Relative(path) : Path.GetFileName(path);

    public static async Task<(Baseline? Baseline, string? Text, Diagnostic? Error)> ReadAsync(
        SourceFile file, string path, string name, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!BaselineMayExist(path))
        {
            return (null, null, null);
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, new System.Text.UTF8Encoding(false, true), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            return (null, null, Unreadable(file, name, [exception.Message]));
        }

        if (Baseline.IsUnrelated(text))
        {
            return (null, text, null);
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(text);
        return baseline is null ? (null, text, Unreadable(file, name, problems)) : (baseline, text, null);
    }

    public static Diagnostic? CheckLegacyText(ContractSheet sheet, Baseline baseline, SourceFile file, string? baselineName = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(file);
        if (baseline.ChecksPromiseText)
        {
            return null;
        }

        var problems = new List<string>();
        CompareNames(sheet.Functions, baseline.Functions);
        CompareNames(sheet.Interfaces.SelectMany(iface => iface.Members), baseline.InterfaceMembers);
        return problems.Count == 0 ? null : Unreadable(file, baselineName ?? Path.GetFileName(Baseline.PathFor(file.Path)), problems);

        void CompareNames(IEnumerable<SheetFunction> entries, IReadOnlyList<BaselineFunction> approved)
        {
            var live = entries.ToDictionary(f => f.Name, StringComparer.Ordinal);
            foreach (BaselineFunction entry in approved)
            {
                if (!live.TryGetValue(entry.Name, out SheetFunction? function))
                {
                    continue;
                }

                foreach (BaselinePromise promise in entry.Promises)
                {
                    SheetPromise? current = promise.Key is null ? null : function.Promises.FirstOrDefault(p =>
                        p.Kind == promise.Kind && p.Key == promise.Key && p.InheritedFrom == promise.InheritedFrom);
                    if (current is not null && current.Text != promise.Text
                        && PromiseTextKey.FromLegacyText(current.Text, current.InheritedFrom, requireContextFree: false, canHaveFields: true) is { } now
                        && PromiseTextKey.FromLegacyText(promise.Text, promise.InheritedFrom, requireContextFree: false, canHaveFields: true) is { } before
                        && now != before)
                    {
                        problems.Add(Baseline.PromiseTextMismatch(entry.Name, promise.Text));
                    }
                }
            }
        }
    }

    private static Diagnostic Unreadable(SourceFile file, string name, IReadOnlyList<string> problems) =>
        new(
            DiagnosticCodes.BaselineUnreadable.Code,
            Severity.Error,
            $"The baseline {name} cannot be used: {string.Join("; ", problems.Select(problem => problem.TrimEnd('.')))}. Nothing is approved until a person restores it.",
            Start(file)) { HasPosition = false };

    public static IReadOnlyList<Diagnostic> Compare(ContractSheet sheet, Baseline baseline, SourceFile file, string? baselineName = null, bool includeWarnings = false)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(file);
        if (CheckLegacyText(sheet, baseline, file, baselineName) is { } invalid)
        {
            return [invalid];
        }

        var diagnostics = CompareExamples(file, baseline, includeWarnings);
        if (baseline.ExamplesOnly)
        {
            return diagnostics;
        }

        if (!baseline.ChecksPromiseText)
        {
            sheet = WithoutTypeRuleHelpers(sheet);
        }

        IEnumerable<SheetFunction> currentEntries = EntriesForComparison(sheet, baseline);
        if (CompareRefinement(sheet.Refinement, baseline.Refines, file) is { } refinement)
        {
            diagnostics.Add(refinement);
            CompareEntries(
                currentEntries.Select(f => f with { Promises = [.. f.Promises.Where(p => p.InheritedFrom is null || p.FromInterface)] }),
                [.. baseline.Functions.Select(f => f with { Promises = [.. f.Promises.Where(p => p.InheritedFrom is null || p.FromInterface)] })],
                file, diagnostics, interfaceMembers: false);
        }
        else
        {
            CompareEntries(currentEntries, baseline.Functions, file, diagnostics, interfaceMembers: false);
        }
        CompareEntries(sheet.Interfaces.SelectMany(iface => iface.Members), baseline.InterfaceMembers, file, diagnostics, interfaceMembers: true);

        CompareTypeFacts(sheet, baseline, file, diagnostics);
        foreach (var (rule, before) in MatchKeeperRules(sheet.KeeperRules, baseline.KeeperRules))
        {
            if (rule is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                    Severity.Error,
                    $"The approved keeper rule of {before!.Name} ('{before.Text}') is gone. A person must approve its removal.",
                    Start(file)) { HasPosition = false });
            }
            else if (before is null)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The keeper rule of {rule.Name} ({rule.Reading}) is not approved yet. A person must approve it.",
                    new SourceLocation(file, rule.Span)));
            }
            else
            {
                CompareTypeRule(rule, before, new SourceLocation(file, rule.Span), diagnostics, "keeper rule");
            }
        }

        var known = new HashSet<string>(baseline.Foreign, StringComparer.Ordinal);
        int newBindings = 0;
        foreach (SheetForeign binding in sheet.Foreign)
        {
            if (!known.Contains(Baseline.ForeignKey(binding.TypeName, binding.Header)))
            {
                newBindings++;
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.ForeignNotApproved.Code,
                    Severity.Error,
                    $"The .NET binding {binding.Name} ({binding.Header}) is not approved yet. Agni takes it on trust, so a person must approve it first.",
                    new SourceLocation(file, binding.Span)));
            }
        }

        int newLibraryAssumptions = sheet.LibraryAssumptions.Except(baseline.LibraryAssumptions).Count();
        if (!sheet.LibraryAssumptions.ToHashSet().SetEquals(baseline.LibraryAssumptions))
        {
            diagnostics.Add(new Diagnostic(DiagnosticCodes.LibraryAssumptionChanged.Code, Severity.Error,
                "The library promises taken on trust have changed. Review them and approve the caller again.", Start(file)) { HasPosition = false });
        }

        MayUseApprovals.Compare(sheet, baseline, file, diagnostics);
        int now = LiveCount(sheet, baseline);
        if (now - newBindings - newLibraryAssumptions > baseline.AssumptionCount)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.AssumptionCountRaised.Code,
                Severity.Error,
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"This file takes {Things(now)} on trust, but a person approved {baseline.AssumptionCount}. A person must approve the higher count."),
                Start(file)) { HasPosition = false });
        }

        if (baseline.AssistReview.Count > 0)
        {
            diagnostics.Add(new Diagnostic(DiagnosticCodes.PromiseNotApproved.Code, Severity.Error,
                $"Promises were {AssistReviewItem.Status}. A person must approve them with agni contracts --approve.", Start(file)) { HasPosition = false });
        }

        if (includeWarnings)
        {
            JsonApprovals.Compare(sheet, baseline, file, diagnostics);
        }

        diagnostics.AddRange(Importance.Check(sheet, baseline, file));
        return [.. diagnostics.OrderBy(d => d.Location.Span.Start)];
    }

    private static List<Diagnostic> CompareExamples(SourceFile file, Baseline baseline, bool includeWarnings)
    {
        var diagnostics = new List<Diagnostic>();
        if (baseline.ApprovedExamples.Count > 0)
        {
            SyntaxTree tree = Parser.Parse(file);
            IReadOnlyDictionary<string, string> tests = ExampleTestContracts(tree);

            foreach ((string name, string body) in baseline.ApprovedExamples)
            {
                string? live = tests.GetValueOrDefault(name);
                bool deleted = live is null;
                if (deleted || live != body)
                {
                    DiagnosticCodeInfo code = deleted ? DiagnosticCodes.PromiseRemovedSinceApproval : DiagnosticCodes.PromiseChangedSinceApproval;
                    string change = deleted ? "is missing" : "has changed";
                    diagnostics.Add(new Diagnostic(code.Code, Severity.Error,
                        $"The test for the approved example '{name}' {change}. Restore the approved test, or ask a person to approve the file again with contracts --approve.",
                        Start(file)) { HasPosition = false });
                }
            }
        }

        if (includeWarnings && baseline.RejectedExamples is { ValueKind: JsonValueKind.Array } rejected)
        {
            foreach (JsonElement example in rejected.EnumerateArray())
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.ExampleRejected.Code, Severity.Warning,
                    $"A person answered no to this example: {example.GetProperty("reading").GetString()}. If the example still gives the right result, run contracts --examples and answer yes. If the example has changed or no longer runs, ask a person to approve the file again with contracts --approve.",
                    Start(file)) { HasPosition = false });
            }
        }

        return diagnostics;
    }

    public static Dictionary<string, string> ExampleTestContracts(SyntaxTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var tests = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (TestSyntax test in new FileSyntax(tree.Root).Tests)
        {
            if ((test.Title as SyntaxNode)?.ChildTokens().FirstOrDefault()?.Token.TextValue is { } title)
            {
                tests.TryAdd(title, Formatter.OneLine(tree, test.Body));
            }
        }

        return tests;
    }

    private static ContractSheet WithoutTypeRuleHelpers(ContractSheet sheet)
    {
        return sheet with
        {
            Functions = [.. sheet.Functions.Select(Known)],
            Interfaces = [.. sheet.Interfaces.Select(iface => iface with { Members = [.. iface.Members.Select(Known)] })],
            TypeFacts = [.. sheet.TypeFacts.Select(KnownFact)],
            DeclaredTypeRules = [.. sheet.DeclaredTypeRules.Select(KnownFact)],
            KeeperRules = [.. sheet.KeeperRules.Select(KnownFact)],
        };

        static SheetFunction Known(SheetFunction function) => function with
        {
            Promises = [.. function.Promises.Select(KnownPromise)],
            ProviderPromises = [.. function.ProviderPromises.Select(KnownPromise)],
        };

        static SheetPromise KnownPromise(SheetPromise promise) =>
            promise with { Helpers = [.. promise.Helpers.Where(static h => !h.IsTypeRule)] };

        static SheetTypeFact KnownFact(SheetTypeFact fact) =>
            fact with { Helpers = [.. fact.Helpers.Where(static h => !h.IsTypeRule)] };
    }

    internal static IEnumerable<SheetFunction> EntriesForComparison(ContractSheet sheet, Baseline? baseline) =>
        baseline is { ProviderPromises: false } ? sheet.Functions
            : sheet.Functions.Select(f => f with { Promises = [.. f.Promises, .. f.ProviderPromises] });

    internal static IEnumerable<(List<SheetPromise> Current, List<BaselinePromise> Prior)> ByPromiseKind(
        IReadOnlyList<SheetPromise> current, IReadOnlyList<BaselinePromise> prior, string kind)
    {
        var now = current.Where(p => p.Kind == kind).ToLookup(p => p.FromInterface ? p.InheritedFrom : null);
        var before = prior.Where(p => p.Kind == kind).ToLookup(p => p.FromInterface ? p.InheritedFrom : null);
        return now.Select(group => group.Key).Union(before.Select(group => group.Key))
            .Select(origin => (now[origin].ToList(), before[origin].ToList()));
    }

    private static Diagnostic? CompareRefinement(SheetRefinement? current, string? approved, SourceFile file)
    {
        if (current?.Target == approved)
        {
            return null;
        }

        const string approval = " A person must approve it with 'agni contracts <file> --approve'.";
        if (current is null)
        {
            SourceLocation start = Start(file);
            return new Diagnostic(DiagnosticCodes.PromiseRemovedSinceApproval.Code, Severity.Error,
                $"The approved refinement 'refines {approved}' was removed." + approval, start,
                fixes: [new SuggestedFix("Restore the approved refinement", [new TextEdit(start, $"refines {approved}\n")], isMachineSafe: false)]);
        }

        var location = new SourceLocation(file, current.Span);
        if (approved is not null)
        {
            return new Diagnostic(DiagnosticCodes.PromiseChangedSinceApproval.Code, Severity.Error,
                $"The approved refinement changed from 'refines {approved}' to 'refines {current.Target}'." + approval, location,
                fixes: [new SuggestedFix("Restore the approved refinement target", [new TextEdit(location, approved)], isMachineSafe: false)]);
        }

        int first = file.GetLineSpan(location.Start.Line).Start;
        int end = location.Start.Line < file.LineCount ? file.GetLineSpan(location.Start.Line + 1).Start : file.Text.Length;
        var line = new SourceLocation(file, new TextSpan(first, end - first));
        return new Diagnostic(DiagnosticCodes.PromiseNotApproved.Code, Severity.Error,
            $"The refinement 'refines {current.Target}' is new." + approval, location,
            fixes: [new SuggestedFix("Remove the new refinement line", [new TextEdit(line, string.Empty)], isMachineSafe: false)]);
    }

    private static void CompareEntries(
        IEnumerable<SheetFunction> entries, IReadOnlyList<BaselineFunction> approvedEntries,
        SourceFile file, List<Diagnostic> diagnostics, bool interfaceMembers)
    {
        string promiseLabel = interfaceMembers ? "interface promise" : "promise";
        var approved = approvedEntries.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (SheetFunction function in entries)
        {
            IReadOnlyList<BaselinePromise> before = approved.Remove(function.Name, out BaselineFunction? found) ? found.Promises : [];
            if (found?.ApprovedIntent is { } intent && intent != function.ApprovalIntent)
            {
                diagnostics.Add(new Diagnostic(DiagnosticCodes.PromiseChangedSinceApproval.Code, Severity.Error,
                    $"The approved description of {function.Name} changed. It was '{intent}' and is now '{function.ApprovalIntent}'. A person must approve the change.",
                    new SourceLocation(file, function.NameSpan)));
            }

            if (found is not null && before.Count > 0 && function.Promises.Count > 0
                && !string.Equals(found.Header, function.Header, StringComparison.Ordinal))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"The header of {function.Name} changed since a person approved its {promiseLabel}s: it was '{found.Header}' and is now '{function.Header}'. The same promise text may now mean something else, so a person must approve it.",
                    new SourceLocation(file, function.NameSpan)));
            }

            if (interfaceMembers)
            {
                CompareOrder(function, function.Promises, before, file, diagnostics, "interface promises");
            }

            foreach (string kind in (string[])["requires", "ensures"])
            {
                foreach (var (current, prior) in ByPromiseKind(function.Promises, before, kind))
                {
                    ComparePromises(function, current, prior, file, diagnostics, promiseLabel);
                }

                List<SheetPromise> currentKind = [.. function.Promises.Where(p => p.Kind == kind)];
                List<BaselinePromise> priorKind = [.. before.Where(p => p.Kind == kind)];
                if (!interfaceMembers)
                {
                    CompareOrder(function, currentKind, priorKind, file, diagnostics, kind + " promises");
                }
            }
        }

        foreach (BaselineFunction gone in approvedEntries.Where(f => approved.ContainsKey(f.Name)))
        {
            foreach (BaselinePromise promise in gone.Promises)
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                    Severity.Error,
                    $"The approved {promiseLabel} '{promise.Text}' of {gone.Name} is gone, because {gone.Name} is no longer in the file. A person must approve its removal.",
                    Start(file)) { HasPosition = false });
            }
        }
    }

    private static void CompareTypeFacts(ContractSheet sheet, Baseline baseline, SourceFile file, List<Diagnostic> diagnostics)
    {
        IReadOnlyList<BaselineTypeFact> approvedFacts = baseline.TypeFacts ?? [];
        var approved = approvedFacts.ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.TypeFacts)
        {
            var location = new SourceLocation(file, fact.Span);
            if (!approved.Remove(fact.Name, out BaselineTypeFact? before) || (fact.Key is not null && before.Uses is null))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The type rule of {fact.Name} ({fact.Reading}) is not approved yet. A person must approve it.",
                    location));
                continue;
            }

            CompareTypeRule(fact, before, location, diagnostics);
            if (fact.Key is null)
            {
                continue;
            }

            IReadOnlyList<string> approvedUses = before.Uses ?? [];
            foreach (string use in approvedUses.Where(u => !fact.Uses.Contains(u, StringComparer.Ordinal)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                    Severity.Error,
                    $"The approved type rule of {fact.Name} no longer applies to {use}. A person must approve its removal.",
                    location));
            }

            foreach (string use in fact.Uses.Where(u => !approvedUses.Contains(u, StringComparer.Ordinal)))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The type rule of {fact.Name} now also applies to {use}, which is not approved yet. A person must approve it.",
                    location));
            }
        }

        var declared = (baseline.DeclaredTypeRules ?? []).ToDictionary(f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.RulesOutsideTypeFacts())
        {
            var location = new SourceLocation(file, fact.Span);
            if (declared.TryGetValue(fact.Name, out BaselineTypeFact? before))
            {
                CompareTypeRule(fact, before, location, diagnostics);
            }
            else if (!approved.ContainsKey(fact.Name))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The type rule of {fact.Name} ({fact.Reading}) is not approved yet. No function header uses it yet, but a person must approve it.",
                    location));
            }
        }

        HashSet<string> live = sheet.DeclaredTypeRules.Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
        foreach (BaselineTypeFact removed in declared.Values.Where(f => !live.Contains(f.Name) && !approved.ContainsKey(f.Name)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                Severity.Error,
                $"The approved type rule of {removed.Name} ('{removed.Text}') is gone, because its declaration was removed.",
                Start(file)) { HasPosition = false });
        }

        foreach (BaselineTypeFact removed in approvedFacts.Where(f => approved.ContainsKey(f.Name)))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                Severity.Error,
                $"The approved type rule of {removed.Name} ('{removed.Text}') is gone, because no function on the sheet uses it any more. A person must approve its removal.",
                Start(file)) { HasPosition = false });
        }
    }

    internal static IEnumerable<(SheetTypeFact? Current, BaselineTypeFact? Before)> MatchKeeperRules(
        IReadOnlyList<SheetTypeFact> current, IReadOnlyList<BaselineTypeFact> approved)
    {
        var currentByKeeper = current.ToLookup(static rule => rule.Name, StringComparer.Ordinal);
        var approvedByKeeper = approved.ToLookup(static rule => rule.Name, StringComparer.Ordinal);
        foreach (string name in currentByKeeper.Select(static group => group.Key)
            .Union(approvedByKeeper.Select(static group => group.Key), StringComparer.Ordinal))
        {
            var unmatched = approvedByKeeper[name].ToList();
            var changedOrNew = new List<SheetTypeFact>();
            foreach (SheetTypeFact rule in currentByKeeper[name])
            {
                int index = unmatched.FindIndex(before => SameFact(before, rule));
                if (index < 0)
                {
                    changedOrNew.Add(rule);
                    continue;
                }

                yield return (rule, unmatched[index]);
                unmatched.RemoveAt(index);
            }

            for (int index = 0; index < Math.Max(changedOrNew.Count, unmatched.Count); index++)
            {
                yield return (changedOrNew.ElementAtOrDefault(index), unmatched.ElementAtOrDefault(index));
            }
        }
    }

    private static void CompareTypeRule(SheetTypeFact fact, BaselineTypeFact before, SourceLocation location, List<Diagnostic> diagnostics, string noun = "type rule")
    {
        if (!SameFact(before, fact))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseChangedSinceApproval.Code,
                Severity.Error,
                $"The {noun} of {fact.Name} changed since a person approved it: it was '{before.Text}' and is now '{fact.Text}'. "
                    + (noun == "keeper rule"
                        ? "The new rule may accept other keeper states, so a person must approve it."
                        : "The new rule decides which values the functions that use it accept, so a person must approve it."),
                location));
        }

        if (fact.Key is null || before.Key is null)
        {
            return;
        }

        foreach ((string helper, bool isNew) in HelperChanges(fact.Helpers, before.Helpers))
        {
            diagnostics.Add(isNew
                ? new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The {noun} of {fact.Name} calls {helper}, whose code is not approved yet. A person must approve it.",
                    location)
                : new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"The {noun} of {fact.Name} calls {helper}, which changed since a person approved the rule. The rule may now accept other values, so a person must approve it.",
                    location));
        }
    }

    public static bool SamePromise(BaselinePromise approved, SheetPromise now)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(now);
        return approved.InheritedFrom == now.InheritedFrom && (approved.Key is not null && now.Key is not null
            ? string.Equals(approved.Key, now.Key, StringComparison.Ordinal)
            : string.Equals(approved.Text, now.Text, StringComparison.Ordinal));
    }

    public static bool SameFact(BaselineTypeFact approved, SheetTypeFact now)
    {
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentNullException.ThrowIfNull(now);
        return approved.Key is not null && now.Key is not null
            ? string.Equals(approved.Key, now.Key, StringComparison.Ordinal)
            : string.Equals(approved.Text, now.Text, StringComparison.Ordinal);
    }

    public static IReadOnlyList<(string Helper, bool IsNew)> HelperChanges(IReadOnlyList<SheetHelper> now, IReadOnlyList<BaselineHelper> approved)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(approved);
        var changes = new List<(string Helper, bool IsNew)>();
        foreach (SheetHelper helper in now)
        {
            BaselineHelper? before = approved.FirstOrDefault(h => string.Equals(h.Name, helper.Name, StringComparison.Ordinal));
            if (before is null || !string.Equals(before.Key, helper.Key, StringComparison.Ordinal))
            {
                changes.Add((helper.Name, before is null));
            }
        }

        return changes;
    }

    public static IReadOnlyList<(string Helper, bool IsNew)> HelperChanges(SheetPromise now, BaselinePromise approved)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(approved);
        return now.Key is null ? [] : HelperChanges(now.Helpers, approved.Key is null ? [] : approved.Helpers);
    }

    public static (SheetPromise Now, BaselinePromise Before)? OrderChange(IReadOnlyList<SheetPromise> now, IReadOnlyList<BaselinePromise> approved)
    {
        ArgumentNullException.ThrowIfNull(now);
        ArgumentNullException.ThrowIfNull(approved);
        var unmatched = approved.Select((p, i) => (Promise: p, Index: i)).ToList();
        int last = -1;
        BaselinePromise? lastPromise = null;
        foreach (SheetPromise promise in now)
        {
            int found = unmatched.FindIndex(p => p.Promise.Kind == promise.Kind && SamePromise(p.Promise, promise));
            if (found < 0)
            {
                continue;
            }

            (BaselinePromise match, int index) = unmatched[found];
            unmatched.RemoveAt(found);
            if (index < last && lastPromise is not null)
            {
                return (promise, lastPromise);
            }

            last = index;
            lastPromise = match;
        }

        return null;
    }

    internal static int LiveCount(ContractSheet sheet, Baseline baseline)
    {
        int carried = 0;
        foreach (SheetFunction function in sheet.Functions)
        {
            BaselineFunction? before = baseline.Functions.FirstOrDefault(f => string.Equals(f.Name, function.Name, StringComparison.Ordinal));
            carried += before is null
                ? 0
                : function.Promises.Count(p => before.Promises.Any(b => b.AcceptedLower && SamePromise(b, p) && p.Verdict <= b.Verdict));
        }

        return sheet.Foreign.Count + sheet.ProofHoles + carried + sheet.LibraryAssumptions.Count;
    }

    public static ContractSheet Accept(ContractSheet sheet, Baseline? old)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        if (old is null)
        {
            return sheet;
        }

        var functions = new List<SheetFunction>();
        foreach (SheetFunction function in sheet.Functions)
        {
            BaselineFunction? before = old.Functions.FirstOrDefault(f => string.Equals(f.Name, function.Name, StringComparison.Ordinal));
            var promises = new List<SheetPromise>();
            foreach (SheetPromise promise in function.Promises)
            {
                BaselinePromise? match = before?.Promises.FirstOrDefault(b => string.Equals(b.Kind, promise.Kind, StringComparison.Ordinal)
                    && SamePromise(b, promise));
                bool lower = match is not null && (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound) || (match.AcceptedLower && promise.Verdict <= match.Verdict));
                promises.Add(lower ? promise with { AcceptedLower = true } : promise);
            }

            functions.Add(function with { Promises = promises });
        }

        return sheet with { Functions = functions };
    }

    private static void ComparePromises(
        SheetFunction function,
        List<SheetPromise> now,
        List<BaselinePromise> before,
        SourceFile file,
        List<Diagnostic> diagnostics,
        string promiseLabel)
    {
        var unmatched = new List<BaselinePromise>(before);
        var added = new List<SheetPromise>();
        foreach (SheetPromise promise in now)
        {
            int index = unmatched.FindIndex(p => SamePromise(p, promise));
            if (index < 0)
            {
                added.Add(promise);
                continue;
            }

            BaselinePromise match = unmatched[index];
            unmatched.RemoveAt(index);
            if (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound))
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.VerdictLowered.Code,
                    Severity.Error,
                    $"The {promiseLabel} '{promise.Text}' of {function.Name} is now {BoundedVerdicts.Name(promise.Verdict, promise.Bound)}, but a person approved it as {BoundedVerdicts.Name(match.Verdict, match.Bound)}. Only a person may accept a lower verdict.",
                    new SourceLocation(file, promise.Span)));
            }

            foreach ((string helper, bool isNew) in HelperChanges(promise, match))
            {
                diagnostics.Add(isNew
                    ? new Diagnostic(
                        DiagnosticCodes.PromiseNotApproved.Code,
                        Severity.Error,
                        $"The {promiseLabel} '{promise.Text}' of {function.Name} calls {helper}, whose code is not approved yet. A person must approve it.",
                        new SourceLocation(file, promise.Span))
                    : new Diagnostic(
                        DiagnosticCodes.PromiseChangedSinceApproval.Code,
                        Severity.Error,
                        $"The {promiseLabel} '{promise.Text}' of {function.Name} calls {helper}, which changed since a person approved the promise. The promise may now mean something else, so a person must approve it.",
                        new SourceLocation(file, promise.Span)));
            }
        }

        for (int i = 0; i < added.Count; i++)
        {
            SheetPromise promise = added[i];
            if (i < unmatched.Count)
            {
                string risk = promise.Kind == "requires" ? "may ask more of every caller" : "may guarantee less";
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseChangedSinceApproval.Code,
                    Severity.Error,
                    $"This {promiseLabel} of {function.Name} changed since a person approved it: it was '{unmatched[i].Text}' and is now '{promise.Text}'. The new {promise.Kind} {risk}, so a person must approve it.",
                    new SourceLocation(file, promise.Span)));
            }
            else
            {
                diagnostics.Add(new Diagnostic(
                    DiagnosticCodes.PromiseNotApproved.Code,
                    Severity.Error,
                    $"The {promiseLabel} '{promise.Text}' of {function.Name} is not approved yet. A person must approve it.",
                    new SourceLocation(file, promise.Span)));
            }
        }

        foreach (BaselinePromise removed in unmatched.Skip(added.Count))
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseRemovedSinceApproval.Code,
                Severity.Error,
                $"The approved {promiseLabel} '{removed.Text}' of {function.Name} was removed. A person must approve its removal.",
                new SourceLocation(file, function.NameSpan)));
        }
    }

    private static void CompareOrder(
        SheetFunction function, IReadOnlyList<SheetPromise> now, IReadOnlyList<BaselinePromise> before,
        SourceFile file, List<Diagnostic> diagnostics, string description)
    {
        if (OrderChange(now, before) is { } moved)
        {
            diagnostics.Add(new Diagnostic(
                DiagnosticCodes.PromiseChangedSinceApproval.Code,
                Severity.Error,
                $"The order of the {description} of {function.Name} changed since a person approved them: '{moved.Now.Text}' now comes after '{moved.Before.Text}'. They are checked in the order written, so an earlier one may no longer guard a later one, and a person must approve the new order.",
                new SourceLocation(file, moved.Now.Span)));
        }
    }

    private static string Things(int count) =>
        count == 1 ? "1 thing" : count.ToString(CultureInfo.InvariantCulture) + " things";

    private static SourceLocation Start(SourceFile file) => new(file, new TextSpan(0, 0));
}
