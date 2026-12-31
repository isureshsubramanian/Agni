using System.Globalization;
using Agni.SpecQuality;

namespace Agni.Lock;

public sealed record ContractChange(string Description, string? Function = null, BaselinePromise? Before = null, SheetPromise? After = null);

public static class BaselineChanges
{
    public static IReadOnlyList<string> Describe(ContractSheet sheet, Baseline? old) => Describe(sheet, old, static _ => "accepted");

    public static IReadOnlyList<ContractChange> Review(ContractSheet sheet, Baseline? old)
    {
        var details = new Dictionary<int, ContractChange>();
        IReadOnlyList<string> lines = Describe(sheet, old, static _ => "reported", details);
        return [.. lines.Select((line, index) => details.GetValueOrDefault(index) ?? new ContractChange(line))];
    }

    internal static IReadOnlyList<string> Describe(ContractSheet sheet, Baseline? old, Func<SheetPromise, string> lowerVerdictOutcome,
        Dictionary<int, ContractChange>? details = null)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var lines = new List<string>();
        string? nowRefines = sheet.Refinement?.Target;
        string? oldRefines = old?.Refines;
        if (nowRefines != oldRefines)
        {
            lines.Add(oldRefines is null ? $"added refinement: refines {nowRefines}"
                : nowRefines is null ? $"removed refinement: refines {oldRefines}"
                : $"changed refinement: was 'refines {oldRefines}', now 'refines {nowRefines}'");
        }

        Entries(ApprovalLock.EntriesForComparison(sheet, old), old?.Functions ?? [], lines, lowerVerdictOutcome, details, interfaceMembers: false);
        Entries(sheet.Interfaces.SelectMany(iface => iface.Members), old?.InterfaceMembers ?? [], lines, lowerVerdictOutcome, details, interfaceMembers: true);

        TypeFacts(sheet, old, lines);
        KeeperRules(sheet, old, lines);
        if (old is not null)
        {
            var now = sheet.Foreign.ToDictionary(static f => Baseline.ForeignKey(f.TypeName, f.Header), StringComparer.Ordinal);
            foreach ((string key, SheetForeign binding) in now.Where(p => !old.Foreign.Contains(p.Key, StringComparer.Ordinal)))
            {
                lines.Add($"added .NET binding {binding.Name}: {binding.Header}");
            }

            lines.AddRange(old.Foreign.Where(k => !now.ContainsKey(k)).Select(static k => "removed .NET binding: " + k));
        }
        else
        {
            lines.AddRange(sheet.Foreign.Select(static f => $"added .NET binding {f.Name}: {f.Header}"));
        }

        IReadOnlyList<LibraryAssumption> priorLibraries = old?.LibraryAssumptions ?? [];
        lines.AddRange(sheet.LibraryAssumptions.Except(priorLibraries).Select(static item => "added library assumption: " + item.Reading));
        lines.AddRange(priorLibraries.Except(sheet.LibraryAssumptions).Select(static item => "removed library assumption: " + item.Reading));

        JsonApprovals.Describe(sheet, old, lines);
        MayUseApprovals.Describe(sheet, old, lines);
        LibraryTextApprovals.Describe(sheet, old, lines);

        int previousCount = old?.AssumptionCount ?? 0;
        int currentCount = details is not null && old is not null ? ApprovalLock.LiveCount(sheet, old) : sheet.AssumptionCount;
        if (currentCount != previousCount)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"assumption count: {previousCount} before, {currentCount} now"));
        }

        return lines;
    }

    private static void Entries(
        IEnumerable<SheetFunction> entries, IReadOnlyList<BaselineFunction> priorEntries, List<string> lines,
        Func<SheetPromise, string> lowerVerdictOutcome, Dictionary<int, ContractChange>? details, bool interfaceMembers)
    {
        string promiseLabel = interfaceMembers ? "interface promise" : "promise";
        string declaration = interfaceMembers ? "interface member" : "function";
        var approved = priorEntries.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (SheetFunction function in entries)
        {
            IReadOnlyList<BaselinePromise> before = approved.Remove(function.Name, out BaselineFunction? found) ? found.Promises : [];
            if (found?.ApprovedIntent is { } intent && intent != function.ApprovalIntent)
            {
                lines.Add($"changed description of {function.Name}: was '{intent}', now '{function.ApprovalIntent}'");
            }

            if (found is not null && before.Count > 0 && function.Promises.Count > 0
                && !string.Equals(found.Header, function.Header, StringComparison.Ordinal))
            {
                lines.Add($"changed header of {function.Name}: was '{found.Header}', now '{function.Header}'");
            }

            if (interfaceMembers)
            {
                Order(function.Name, function.Promises, before, lines, "interface promises", details);
            }

            foreach (string kind in (string[])["requires", "ensures"])
            {
                List<SheetPromise> current = [.. function.Promises.Where(p => p.Kind == kind)];
                List<BaselinePromise> prior = [.. before.Where(p => p.Kind == kind)];
                foreach (var (now, approvedKind) in ApprovalLock.ByPromiseKind(current, prior, kind))
                {
                    Promises(function.Name, now, approvedKind, lines, promiseLabel, lowerVerdictOutcome, details);
                }

                if (!interfaceMembers)
                {
                    Order(function.Name, current, prior, lines, kind + " promises", details);
                }
            }
        }

        foreach (BaselineFunction gone in approved.Values)
        {
            foreach (BaselinePromise promise in gone.Promises)
            {
                string line = $"removed {promiseLabel} of {gone.Name} (the {declaration} is gone): {promise.Text}";
                details?.Add(lines.Count, new(line, gone.Name, promise));
                lines.Add(line);
            }
        }
    }

    private static void TypeFacts(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        var approved = (old?.TypeFacts ?? []).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.TypeFacts)
        {
            if (!approved.Remove(fact.Name, out BaselineTypeFact? before) || (fact.Key is not null && before.Uses is null))
            {
                lines.Add($"added type rule of {fact.Name}: {fact.Reading}");
                continue;
            }

            if (!ApprovalLock.SameFact(before, fact))
            {
                lines.Add($"changed type rule of {fact.Name}: was '{before.Text}', now '{fact.Text}'");
            }

            if (fact.Key is null)
            {
                continue;
            }

            foreach ((string helper, bool isNew) in ApprovalLock.HelperChanges(fact.Helpers, before.Helpers))
            {
                lines.Add(isNew
                    ? $"added helper {helper} called by type rule of {fact.Name}"
                    : $"changed helper {helper} called by type rule of {fact.Name}");
            }

            IReadOnlyList<string> uses = before.Uses ?? [];
            lines.AddRange(uses.Where(u => !fact.Uses.Contains(u, StringComparer.Ordinal)).Select(u => $"removed use of type rule {fact.Name}: {u}"));
            lines.AddRange(fact.Uses.Where(u => !uses.Contains(u, StringComparer.Ordinal)).Select(u => $"added use of type rule {fact.Name}: {u}"));
        }

        lines.AddRange(approved.Values.Select(static f => $"removed type rule of {f.Name}: {f.Text}"));

        var declared = (old?.DeclaredTypeRules ?? []).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.RulesOutsideTypeFacts())
        {
            if (!declared.TryGetValue(fact.Name, out BaselineTypeFact? before))
            {
                lines.Add($"added type rule of {fact.Name}: {fact.Reading}");
            }
            else
            {
                if (!ApprovalLock.SameFact(before, fact))
                {
                    lines.Add($"changed type rule of {fact.Name}: was '{before.Text}', now '{fact.Text}'");
                }

                if (fact.Key is not null && before.Key is not null)
                {
                    foreach ((string helper, bool isNew) in ApprovalLock.HelperChanges(fact.Helpers, before.Helpers))
                    {
                        lines.Add(isNew
                            ? $"added helper {helper} called by type rule of {fact.Name}"
                            : $"changed helper {helper} called by type rule of {fact.Name}");
                    }
                }
            }
        }

        HashSet<string> live = sheet.DeclaredTypeRules.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        lines.AddRange(declared.Values.Where(f => !live.Contains(f.Name) && !approved.ContainsKey(f.Name))
            .Select(static f => $"removed type rule of {f.Name}: {f.Text}"));
    }

    private static void KeeperRules(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        foreach (var (rule, before) in ApprovalLock.MatchKeeperRules(sheet.KeeperRules, old?.KeeperRules ?? []))
        {
            if (rule is null)
            {
                lines.Add($"removed keeper rule of {before!.Name}: {before.Text}");
            }
            else if (before is null)
            {
                lines.Add($"added keeper rule of {rule.Name}: {rule.Reading}");
            }
            else
            {
                if (!ApprovalLock.SameFact(before, rule))
                {
                    lines.Add($"changed keeper rule of {rule.Name}: was '{before.Text}', now '{rule.Text}'");
                }

                if (rule.Key is not null && before.Key is not null)
                {
                    foreach (var (helper, isNew) in ApprovalLock.HelperChanges(rule.Helpers, before.Helpers))
                    {
                        lines.Add(isNew
                            ? $"added helper {helper} called by keeper rule of {rule.Name}"
                            : $"changed helper {helper} called by keeper rule of {rule.Name}");
                    }
                }
            }
        }
    }

    private static void Promises(string function, List<SheetPromise> now, List<BaselinePromise> before, List<string> lines,
        string promiseLabel, Func<SheetPromise, string> lowerVerdictOutcome, Dictionary<int, ContractChange>? details)
    {
        var unmatched = new List<BaselinePromise>(before);
        var added = new List<SheetPromise>();
        foreach (SheetPromise promise in now)
        {
            int index = unmatched.FindIndex(p => ApprovalLock.SamePromise(p, promise));
            if (index < 0)
            {
                added.Add(promise);
                continue;
            }

            BaselinePromise match = unmatched[index];
            unmatched.RemoveAt(index);
            if (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound))
            {
                string current = details is not null && promise.Broken is not null ? "Broken" : BoundedVerdicts.Name(promise.Verdict, promise.Bound);
                string line = $"lower verdict {lowerVerdictOutcome(promise)} for {function}: {promise.Text} ({BoundedVerdicts.Name(match.Verdict, match.Bound)} before, {current} now)";
                details?.Add(lines.Count, new(line, function, match, promise));
                lines.Add(line);
            }

            foreach ((string helper, bool isNew) in ApprovalLock.HelperChanges(promise, match))
            {
                string line = isNew
                    ? $"added helper {helper} called by {promiseLabel} of {function}: {promise.Text}"
                    : $"changed helper {helper} called by {promiseLabel} of {function}: {promise.Text}";
                details?.Add(lines.Count, new(line, function));
                lines.Add(line);
            }
        }

        for (int i = 0; i < added.Count; i++)
        {
            string line = i < unmatched.Count
                ? $"changed {promiseLabel} of {function}: was '{unmatched[i].Text}', now '{added[i].Text}'"
                : $"added {promiseLabel} of {function}: {added[i].Text}";
            details?.Add(lines.Count, new(line, function, i < unmatched.Count ? unmatched[i] : null, added[i]));
            lines.Add(line);
        }

        foreach (BaselinePromise removed in unmatched.Skip(added.Count))
        {
            string line = $"removed {promiseLabel} of {function}: {removed.Text}";
            details?.Add(lines.Count, new(line, function, removed));
            lines.Add(line);
        }
    }

    private static void Order(
        string function, IReadOnlyList<SheetPromise> now, IReadOnlyList<BaselinePromise> before, List<string> lines, string description,
        Dictionary<int, ContractChange>? details)
    {
        if (ApprovalLock.OrderChange(now, before) is { } moved)
        {
            string line = $"changed order of {description} of {function}: '{moved.Now.Text}' now comes after '{moved.Before.Text}'";
            details?.Add(lines.Count, new(line, function));
            lines.Add(line);
        }
    }
}
