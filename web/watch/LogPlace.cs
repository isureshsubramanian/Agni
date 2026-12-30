using System.Text;

namespace AgniWatch;

public static class LogPlace
{
    private const string Usual = "logs";
    private const string Setting = "log_folder";
    private const string SettingsName = "web.settings";
    private const string Named = "Repair it, or name the log folder with --log.";
    private const int Largest = 64 * 1024;

    private static readonly UTF8Encoding Utf8 = new(false, true);

    public static (string? Folder, string Problem) Find(string websiteFolder)
    {
        (string? folder, string problem) = Read(Path.Combine(websiteFolder, SettingsName));
        return folder is null || Directory.Exists(Path.Combine(websiteFolder, folder)) ? (folder, problem)
            : (null, $"No website was ever started here: there is no log folder {LogText.Clean(folder)}. Go to the start folder of the website, or name the log folder with --log.");
    }

    internal static bool IsAllowed(string folder) =>
        !Path.IsPathRooted(folder) && folder.Split(['/', '\\']).All(static part =>
            part is not ("" or "." or "..") && !part.EndsWith('.') && !part.EndsWith(' ') && !part.Contains(':') && !part.Any(char.IsControl));

    private static (string? Folder, string Problem) Read(string path)
    {
        string text;
        try
        {
            using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            byte[] bytes = new byte[Largest + 1];
            int count = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
            if (count > Largest)
            {
                return Unknown($"{SettingsName} is too large");
            }

            ReadOnlySpan<byte> content = bytes.AsSpan(0, count);
            text = Utf8.GetString(content.StartsWith("\uFEFF"u8) ? content[3..] : content);
        }
        catch (FileNotFoundException)
        {
            return new FileInfo(path).LinkTarget is null ? (Usual, "") : Unknown($"{SettingsName} is a link that leads nowhere");
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return Unknown($"{SettingsName} cannot be read");
        }

        string[] named = [.. text.Split(['\r', '\n']).Select(static line => line.Split('=', 2, StringSplitOptions.TrimEntries))
            .Where(static parts => parts[0] == Setting).Select(static parts => parts.Length == 2 ? parts[1] : "")];
        return named.Length == 0 ? (Usual, "")
            : named.Length > 1 ? Unknown($"{SettingsName} names {Setting} more than once")
            : IsAllowed(named[0]) ? (named[0].Replace('\\', Path.DirectorySeparatorChar), "")
            : Unknown($"{SettingsName} names a {Setting} that is not allowed");
    }

    private static (string? Folder, string Problem) Unknown(string why) =>
        (null, $"It is not known where this website keeps its records: {why}. {Named}");
}
