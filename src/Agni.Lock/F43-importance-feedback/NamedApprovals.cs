using System.Text.Json;
using Agni.SpecQuality;

namespace Agni.Lock;

public static class NamedApprovals
{
    public static bool Valid(string name) => !string.IsNullOrWhiteSpace(name) && name.Trim().Length <= 100 && !name.Any(char.IsControl);

    public static Dictionary<string, IReadOnlyList<string>> Read(JsonElement root, List<string> problems)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        if (!root.TryGetProperty("approvals", out JsonElement value))
        {
            return result;
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            problems.Add("approvals must be an object");
            return result;
        }

        foreach (JsonProperty property in value.EnumerateObject())
        {
            var names = new List<string>();
            if (property.Value.ValueKind != JsonValueKind.Array)
            {
                problems.Add("approvals must contain name lists");
                continue;
            }

            foreach (JsonElement item in property.Value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !Valid(item.GetString()!))
                {
                    problems.Add("invalid approval name");
                    continue;
                }

                string name = item.GetString()!.Trim();
                if (!names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }

            if (!result.TryAdd(property.Name, names))
            {
                problems.Add("duplicate approval function");
            }
        }

        return result;
    }

    public static Dictionary<string, IReadOnlyList<string>> Accept(ContractSheet sheet, Baseline? old, string? name)
    {
        var result = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (string function in old?.Important ?? [])
        {
            SheetFunction? now = sheet.Functions.FirstOrDefault(f => f.Name == function);
            BaselineFunction? before = old?.Functions.FirstOrDefault(f => f.Name == function);
            bool same = now is not null && before is not null && now.Header == before.Header && !LabelApprovals.Gains(now, before, old!)
                && now.Promises.Select(p => (p.Kind, p.Text, p.Verdict)).SequenceEqual(before.Promises.Select(p => (p.Kind, p.Text, p.Verdict)))
                && now.Promises.Zip(before.Promises).All(static pair => ApprovalLock.SamePromise(pair.Second, pair.First) && ApprovalLock.HelperChanges(pair.First, pair.Second).Count == 0);
            var names = same && old!.Approvals.TryGetValue(function, out var previous) ? previous.ToList() : [];
            if (name is not null && !names.Contains(name, StringComparer.Ordinal))
            {
                names.Add(name);
            }

            result.Add(function, names);
        }

        return result;
    }
}
