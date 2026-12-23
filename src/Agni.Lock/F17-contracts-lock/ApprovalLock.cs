using System.Globalization;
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

    public static async Task<IReadOnlyList<Diagnostic>> CheckAsync(ContractSheet sheet, SourceFile file, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(file);
        string path = Baseline.PathFor(file.Path);
        if (!BaselineMayExist(path))
        {
            return [];
        }

        string text;
        try
        {
            text = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [Unreadable(file, path, [exception.Message])];
        }

        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(text);
        return baseline is null ? [Unreadable(file, path, problems)] : Compare(sheet, baseline, file);
    }

    private static Diagnostic Unreadable(SourceFile file, string path, IReadOnlyList<string> problems) =>
        new(
            DiagnosticCodes.BaselineUnreadable.Code,
            Severity.Error,
            $"The baseline {Path.GetFileName(path)} cannot be used: {string.Join("; ", problems)}. Nothing is approved until a person restores it.",
            Start(file)) { HasPosition = false };

    public static IReadOnlyList<Diagnostic> Compare(ContractSheet sheet, Baseline baseline, SourceFile file)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(file);
        var diagnostics = new List<Diagnostic>();
        if (CompareRefinement(sheet.Refinement, baseline.Refines, file) is { } refinement)
        {
            diagnostics.Add(refinement);
            CompareEntries(
                sheet.Functions.Select(f => f with { Promises = [.. f.Promises.Where(p => p.InheritedFrom is null)] }),
                [.. baseline.Functions.Select(f => f with { Promises = [.. f.Promises.Where(p => p.InheritedFrom is null)] })],
                file, diagnostics, interfaceMembers: false);
        }
        else
        {
            CompareEntries(sheet.Functions, baseline.Functions, file, diagnostics, interfaceMembers: false);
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

        diagnostics.AddRange(Importance.Check(sheet, baseline, file));
        return [.. diagnostics.OrderBy(d => d.Location.Span.Start)];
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
                List<SheetPromise> current = [.. function.Promises.Where(p => p.Kind == kind)];
                List<BaselinePromise> prior = [.. before.Where(p => p.Kind == kind)];
                ComparePromises(function, current, prior, file, diagnostics, promiseLabel);
                if (!interfaceMembers)
                {
                    CompareOrder(function, current, prior, file, diagnostics, kind + " promises");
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

    private static int LiveCount(ContractSheet sheet, Baseline baseline)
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
