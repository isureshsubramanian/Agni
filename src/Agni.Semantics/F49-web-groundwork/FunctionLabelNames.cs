namespace Agni.Semantics;

public static class FunctionLabelNames
{
    public static IReadOnlyList<FunctionLabels> Each { get; } =
        [FunctionLabels.ReadsDatabase, FunctionLabels.ChangesDatabase, FunctionLabels.Network, FunctionLabels.ReadsFiles, FunctionLabels.WritesFiles, FunctionLabels.OtherDotNet];

    public static string Name(FunctionLabels label) => label switch
    {
        FunctionLabels.ReadsDatabase => "reads database",
        FunctionLabels.ChangesDatabase => "changes database",
        FunctionLabels.Network => "network",
        FunctionLabels.ReadsFiles => "reads files",
        FunctionLabels.WritesFiles => "writes files",
        FunctionLabels.OtherDotNet => "other .NET code",
        _ => throw new ArgumentOutOfRangeException(nameof(label), "Only a single label has a name."),
    };

    public static IReadOnlyList<string> Names(FunctionLabels labels) => [.. In(labels).Select(Name)];

    public static IEnumerable<FunctionLabels> In(FunctionLabels labels) => Each.Where(label => labels.HasFlag(label));

    public static FunctionLabels? Parse(string? name)
    {
        foreach (FunctionLabels label in Each)
        {
            if (string.Equals(Name(label), name, StringComparison.Ordinal))
            {
                return label;
            }
        }

        return null;
    }

    public static string Does(FunctionLabels labels) =>
        labels == FunctionLabels.Everything ? "can touch anything outside the program" : Joined([.. In(labels).Select(Verb)]);

    public static string Joined(IReadOnlyList<string> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return parts.Count switch
        {
            0 => string.Empty,
            1 => parts[0],
            _ => string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1],
        };
    }

    private static string Verb(FunctionLabels label) => label switch
    {
        FunctionLabels.ReadsDatabase => "reads the database",
        FunctionLabels.ChangesDatabase => "changes the database",
        FunctionLabels.Network => "uses the network",
        FunctionLabels.ReadsFiles => "reads files",
        FunctionLabels.WritesFiles => "writes files",
        FunctionLabels.OtherDotNet => "runs other .NET code",
        _ => throw new ArgumentOutOfRangeException(nameof(label), "Only a single label has a verb."),
    };
}
