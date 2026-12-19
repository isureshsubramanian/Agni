using Agni.Runtime;

namespace Agni.Fallbacks;

public static class StopReason
{
    private const string Where = " at ";

    private static readonly string[] Phrases =
    [
        .. Enum.GetValues<StopKind>()
            .Select(static k => ProgramStop.Format(k, new SourceLocation("x", 1, 1), string.Empty))
            .Select(static t => t[ProgramStop.Prefix.Length..t.LastIndexOf(Where, StringComparison.Ordinal)])
            .Where(static p => p.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .OrderByDescending(static p => p.Length),
    ];

    public static string Key(string? message)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        string? line = message.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(static l => l.StartsWith(ProgramStop.Prefix, StringComparison.Ordinal));
        if (line is null)
        {
            return message.Trim();
        }

        string rest = line[ProgramStop.Prefix.Length..].TrimEnd();
        int at = rest.LastIndexOf(Where, StringComparison.Ordinal);
        string body = at < 0 ? rest : rest[..at];
        string? phrase = Phrases.FirstOrDefault(p =>
            string.Equals(body, p, StringComparison.Ordinal)
            || body.StartsWith(p + " in ", StringComparison.Ordinal)
            || body.StartsWith(p + ": ", StringComparison.Ordinal));
        return phrase ?? body;
    }
}
