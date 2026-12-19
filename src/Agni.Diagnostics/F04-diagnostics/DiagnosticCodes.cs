namespace Agni.Diagnostics;

public sealed record DiagnosticCodeInfo(string Code, string Title, string Explanation);

public static class DiagnosticCodes
{
    public static readonly DiagnosticCodeInfo NoPackagesAllowed = new(
        "AGNI0001",
        "No packages allowed",
        "The Agni compiler is built only from what ships inside the .NET SDK. A project referenced a NuGet "
        + "package, which is not allowed in product code or test code. Remove the package reference.");

    public static IReadOnlyList<DiagnosticCodeInfo> All { get; } =
    [
        NoPackagesAllowed,
    ];

    public static DiagnosticCodeInfo? Find(string code)
    {
        foreach (DiagnosticCodeInfo info in All)
        {
            if (string.Equals(info.Code, code, StringComparison.Ordinal))
            {
                return info;
            }
        }

        return null;
    }

    public static bool IsWellFormed(string? code) =>
        code is { Length: 8 }
        && code.StartsWith("AGNI", StringComparison.Ordinal)
        && code.AsSpan(4).IndexOfAnyExceptInRange('0', '9') < 0;

    public static IReadOnlyList<string> Check(IReadOnlyList<DiagnosticCodeInfo> codes)
    {
        ArgumentNullException.ThrowIfNull(codes);
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string? previous = null;
        foreach (DiagnosticCodeInfo info in codes)
        {
            if (!IsWellFormed(info.Code))
            {
                problems.Add($"'{info.Code}' is not a code; codes are AGNI followed by four digits.");
            }

            if (!seen.Add(info.Code))
            {
                problems.Add($"{info.Code} is listed more than once.");
            }

            if (string.IsNullOrWhiteSpace(info.Title))
            {
                problems.Add($"{info.Code} has no title.");
            }

            if (string.IsNullOrWhiteSpace(info.Explanation))
            {
                problems.Add($"{info.Code} has no explanation.");
            }

            if (previous is not null && string.CompareOrdinal(previous, info.Code) > 0)
            {
                problems.Add($"{info.Code} comes after {previous}; keep the list in code order.");
            }

            previous = info.Code;
        }

        return problems;
    }
}
