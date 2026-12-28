using System.Globalization;
using System.Text;

namespace AgniWeb.Front;

internal static class SettingsText
{
    private const int MostTextBytes = 64 * 1024;
    private const int Kilobyte = 1024;
    private const int Megabyte = Kilobyte * Kilobyte;
    private const string LogName = "log_folder";
    private const string VersionName = "version";
    private const string VersionRule = "the version of your website, 1 to 40 letters, digits, dots, plus or minus signs, such as 1.4.2";
    private const string LogRule = "a relative folder inside the program folder, with no parent steps or symbolic links";

    private sealed record Number(string Name, int Least, int Most, Func<Settings, int, Settings> Set)
    {
        public string Range => string.Create(CultureInfo.InvariantCulture, $"a whole number from {Least} to {Most}");
    }

    private static readonly Number[] Numbers =
    [
        new("copies", 1, 64, static (s, n) => s with { Copies = n }),
        new("address_bytes", 2 * Kilobyte, 16 * Kilobyte, static (s, n) => s with { AddressBytes = n }),
        new("header_bytes", 8 * Kilobyte, 64 * Kilobyte, static (s, n) => s with { HeaderBytes = n }),
        new("header_count", 30, 200, static (s, n) => s with { HeaderCount = n }),
        new("body_bytes", Kilobyte, 10 * Megabyte, static (s, n) => s with { BodyBytes = n }),
        new("answer_bytes", Kilobyte, 10 * Megabyte, static (s, n) => s with { AnswerBytes = n }),
        new("header_seconds", 1, 60, static (s, n) => s with { HeaderSeconds = n }),
        new("request_seconds", 1, 300, static (s, n) => s with { RequestSeconds = n }),
        new("idle_seconds", 5, 920, static (s, n) => s with { IdleSeconds = n }),
        new("slowest_bytes_per_second", 240, 10_000, static (s, n) => s with { SlowestBytesPerSecond = n }),
        new("connections", 100, 50_000, static (s, n) => s with { Connections = n }),
        new("connections_per_network", 10, 1_000, static (s, n) => s with { ConnectionsPerNetwork = n }),
        new("requests_per_minute_person", 1, 3_000, static (s, n) => s with { RequestsPerMinutePerson = n }),
        new("requests_per_minute_network", 1, 12_000, static (s, n) => s with { RequestsPerMinuteNetwork = n }),
        new("target_milliseconds", 10, 60_000, static (s, n) => s with { TargetMilliseconds = n }),
        new("target_percent", 50, 100, static (s, n) => s with { TargetPercent = n }),
        new("log_days", 1, 3_650, static (s, n) => s with { LogDays = n }),
        new("log_megabytes", 100, 1_000_000, static (s, n) => s with { LogMegabytes = n }),
    ];

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static Settings Read(StartOrder order, List<string> problems)
    {
        string text = ReadText(order, problems);
        Settings settings = new();
        HashSet<string> seen = new(StringComparer.Ordinal);
        using StringReader reader = new(text);
        int line = 0;
        while (reader.ReadLine() is { } written)
        {
            line++;
            written = written.Trim();
            if (written.Length == 0 || written[0] == '#' && !written.Contains('\0'))
            {
                continue;
            }

            settings = ReadLine(settings, order.Folder, written, line, seen, problems);
        }

        if (!seen.Contains(LogName) && !CanUseLogFolder(order.Folder, settings.LogFolder))
        {
            problems.Add($"Line 0: the default {LogName} must be {LogRule}.");
        }

        return settings;
    }

    public static bool CanUseLogFolder(string root, string folder)
    {
        try
        {
            string[] parts = folder.Split(['/', '\\']);
            if (Path.IsPathRooted(folder) || parts.Any(static part =>
                part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Contains(':') || part.Any(char.IsControl)))
            {
                return false;
            }

            string path = root;
            foreach (string part in parts)
            {
                path = Path.Combine(path, part);
                if (Attributes(path) is { } attributes &&
                    (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
                {
                    return false;
                }
            }

            return Attributes(Path.Combine(path, "security.log")) is not { } log ||
                (log & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == 0;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static FileAttributes? Attributes(string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static string ReadText(StartOrder order, List<string> problems)
    {
        try
        {
            if (order.SettingsText.Length != 0)
            {
                if (order.SettingsText.Length <= MostTextBytes && Utf8.GetByteCount(order.SettingsText) <= MostTextBytes)
                {
                    return order.SettingsText;
                }

                return TooMuchText(problems);
            }

            using FileStream file = File.OpenRead(Path.Combine(order.Folder, "web.settings"));
            byte[] bytes = new byte[MostTextBytes + 1];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count == bytes.Length)
            {
                return TooMuchText(problems);
            }

            ReadOnlySpan<byte> contents = bytes.AsSpan(0, count);
            return Utf8.GetString(contents.StartsWith("\uFEFF"u8) ? contents[3..] : contents);
        }
        catch (FileNotFoundException)
        {
            return "";
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or EncoderFallbackException or DecoderFallbackException)
        {
            problems.Add("Line 1: web.settings must be a readable UTF-8 text file.");
            return "";
        }
    }

    private static string TooMuchText(List<string> problems)
    {
        problems.Add(string.Create(CultureInfo.InvariantCulture, $"Line 1: web.settings may contain at most {MostTextBytes} UTF-8 bytes."));
        return "";
    }

    private static Settings ReadLine(Settings settings, string root, string written, int line, HashSet<string> seen, List<string> problems)
    {
        int equals = written.IndexOf('=');
        string name = (equals < 0 ? written : written[..equals]).Trim();
        Number? number = Array.Find(Numbers, rule => rule.Name == name);
        if (number is null && name is not (LogName or VersionName))
        {
            string shown = name.Length is > 0 and <= 64 && name.All(static c => char.IsAsciiLetterOrDigit(c) || c == '_') ? name : "(invalid name)";
            (string nearest, string range) = Nearest(shown);
            AddProblem(problems, line, $"The setting {shown} is unknown. Did you mean {nearest}? It must be {range}.");
            return settings;
        }

        string expected = number?.Range ?? (name == LogName ? LogRule : VersionRule);
        if (!seen.Add(name))
        {
            AddProblem(problems, line, $"{name} appears more than once. Give it once as {expected}.");
            return settings;
        }

        string value = equals < 0 ? "" : written[(equals + 1)..].Trim();
        if (number is not null)
        {
            if (TryNumber(value, out int parsed) && parsed >= number.Least && parsed <= number.Most)
            {
                return number.Set(settings, parsed);
            }
        }
        else if (name == VersionName)
        {
            if (value.Length is > 0 and <= 40 && value.All(static c => char.IsAsciiLetterOrDigit(c) || c is '.' or '+' or '-'))
            {
                return settings with { Version = value };
            }
        }
        else if (CanUseLogFolder(root, value))
        {
            return settings with { LogFolder = value.Replace('\\', Path.DirectorySeparatorChar) };
        }

        AddProblem(problems, line, $"{name} must be {expected}.");
        return settings;
    }

    private static bool TryNumber(string value, out int parsed)
    {
        parsed = 0;
        bool digitBefore = false;
        foreach (char c in value)
        {
            if (c == '_' && digitBefore)
            {
                digitBefore = false;
                continue;
            }

            if (!char.IsAsciiDigit(c) || parsed > (int.MaxValue - (c - '0')) / 10)
            {
                return false;
            }

            parsed = (parsed * 10) + (c - '0');
            digitBefore = true;
        }

        return digitBefore;
    }

    private static (string Name, string Range) Nearest(string name)
    {
        Number nearest = Numbers.MinBy(rule => Distance(name, rule.Name)) ?? Numbers[0];
        return new[] { (Name: nearest.Name, Range: nearest.Range), (Name: LogName, Range: LogRule), (Name: VersionName, Range: VersionRule) }
            .MinBy(one => Distance(name, one.Name));
    }

    private static int Distance(string written, string known)
    {
        Span<int> row = stackalloc int[known.Length + 1];
        for (int k = 0; k < row.Length; k++)
        {
            row[k] = k;
        }

        foreach (char c in written)
        {
            int corner = row[0]++;
            for (int k = 1; k < row.Length; k++)
            {
                int above = row[k];
                row[k] = Math.Min(Math.Min(above, row[k - 1]) + 1, corner + (char.ToLowerInvariant(c) == known[k - 1] ? 0 : 1));
                corner = above;
            }
        }

        return row[^1];
    }

    private static void AddProblem(List<string> problems, int line, string text) =>
        problems.Add(string.Create(CultureInfo.InvariantCulture, $"Line {line}: {text}"));
}
