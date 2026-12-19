using System.Globalization;
using Agni.SpecQuality;

namespace Agni.Lock;

public static class BaselineChanges
{
    public static IReadOnlyList<string> Describe(ContractSheet sheet, Baseline? old)
    {
        ArgumentNullException.ThrowIfNull(sheet);
        var lines = new List<string>();
        var approved = (old?.Functions ?? []).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (SheetFunction function in sheet.Functions)
        {
            IReadOnlyList<BaselinePromise> before = approved.Remove(function.Name, out BaselineFunction? found) ? found.Promises : [];
            if (found is not null && before.Count > 0 && function.Promises.Count > 0
                && !string.Equals(found.Header, function.Header, StringComparison.Ordinal))
            {
                lines.Add($"changed header of {function.Name}: was '{found.Header}', now '{function.Header}'");
            }

            foreach (string kind in (string[])["requires", "ensures"])
            {
                Promises(function.Name, [.. function.Promises.Where(p => p.Kind == kind)], [.. before.Where(p => p.Kind == kind)], lines);
            }
        }

        foreach (BaselineFunction gone in approved.Values)
        {
            lines.AddRange(gone.Promises.Select(p => $"removed promise of {gone.Name} (the function is gone): {p.Text}"));
        }

        TypeFacts(sheet, old, lines);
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

        int before2 = old?.AssumptionCount ?? 0;
        if (sheet.AssumptionCount != before2)
        {
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"assumption count: {before2} before, {sheet.AssumptionCount} now"));
        }

        return lines;
    }

    private static void TypeFacts(ContractSheet sheet, Baseline? old, List<string> lines)
    {
        var approved = (old?.TypeFacts ?? []).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        foreach (SheetTypeFact fact in sheet.TypeFacts)
        {
            if (!approved.Remove(fact.Name, out BaselineTypeFact? before))
            {
                lines.Add($"added type rule of {fact.Name}: {fact.Reading}");
            }
            else if (!string.Equals(before.Text, fact.Text, StringComparison.Ordinal))
            {
                lines.Add($"changed type rule of {fact.Name}: was '{before.Text}', now '{fact.Text}'");
            }
        }

        lines.AddRange(approved.Values.Select(static f => $"removed type rule of {f.Name}: {f.Text}"));
    }

    private static void Promises(string function, List<SheetPromise> now, List<BaselinePromise> before, List<string> lines)
    {
        var unmatched = new List<BaselinePromise>(before);
        var added = new List<SheetPromise>();
        foreach (SheetPromise promise in now)
        {
            int index = unmatched.FindIndex(p => string.Equals(p.Text, promise.Text, StringComparison.Ordinal));
            if (index < 0)
            {
                added.Add(promise);
                continue;
            }

            BaselinePromise match = unmatched[index];
            unmatched.RemoveAt(index);
            if (BoundedVerdicts.IsLower(promise.Verdict, promise.Bound, match.Verdict, match.Bound))
            {
                lines.Add($"lower verdict accepted for {function}: {promise.Text} ({BoundedVerdicts.Name(match.Verdict, match.Bound)} before, {BoundedVerdicts.Name(promise.Verdict, promise.Bound)} now)");
            }
        }

        for (int i = 0; i < added.Count; i++)
        {
            lines.Add(i < unmatched.Count
                ? $"changed promise of {function}: was '{unmatched[i].Text}', now '{added[i].Text}'"
                : $"added promise of {function}: {added[i].Text}");
        }

        lines.AddRange(unmatched.Skip(added.Count).Select(p => $"removed promise of {function}: {p.Text}"));
    }
}
