using System.Text.RegularExpressions;

namespace AgniWeb.Tool;

internal static partial class BuildOutput
{
    private const string HarmlessQuestion = "xcode-select: error: tool 'xcodebuild' requires Xcode, but active developer directory";

    private static readonly string[] NetworkCodes = ["NU1301", "NU1101", "NU1102", "NU1103", "NU1100"];

    public static string? Problem(int exitCode, string output)
    {
        string[] lines = [.. output.ReplaceLineEndings("\n").Split('\n').Select(static line => line.Trim()).Where(static line => line.Length > 0)];
        string[] said = [.. lines.Where(static line => Trouble().IsMatch(line) && !line.StartsWith(HarmlessQuestion, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal)];
        if (said.Any(static line => NetworkCodes.Any(code => line.Contains(code, StringComparison.Ordinal))))
        {
            return "The first build needs about 60 MB of Microsoft's own files from nuget.org, and they could not be downloaded. Check the network connection and run agniweb build again.";
        }

        if (said.Any(static line => NativeWarning().IsMatch(line)))
        {
            return "A part of the front program is not safe in a native program, so nothing was made. This is a mistake in agniweb, not in your program. .NET says:\n" + string.Join('\n', said.Take(5));
        }

        return exitCode == 0 && said.Length == 0
            ? null
            : "The front program could not be made. The tools said:\n" + string.Join('\n', (said.Length > 0 ? said : lines).TakeLast(5));
    }

    [GeneratedRegex(@"\b(?:warning|error)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Trouble();

    [GeneratedRegex(@"\b(?:warning|error) (?:IL|AOT)\d{4}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NativeWarning();
}
