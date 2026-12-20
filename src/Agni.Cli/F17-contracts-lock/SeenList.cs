namespace Agni.Cli;

internal static class SeenList
{
    public const string All = "all";

    public static string[]? Parse(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string[] ids = [.. value.Split(',').Select(static id => id.Trim())];
        if (ids.Any(string.IsNullOrEmpty) || (ids.Length > 1 && ids.Contains(All, StringComparer.Ordinal)))
        {
            return null;
        }

        return [.. ids.Distinct(StringComparer.Ordinal)];
    }
}
