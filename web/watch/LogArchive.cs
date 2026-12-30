using System.Globalization;

namespace AgniWatch;

internal sealed record LogArchive(string Name, DateOnly Day, int Part, long Length)
{
    private const string Start = "security-";
    private const string End = ".log";
    private const string DayForm = "yyyy-MM-dd";

    public static string NameOf(DateOnly day, int part) =>
        string.Create(CultureInfo.InvariantCulture, $"{Start}{day.ToString(DayForm, CultureInfo.InvariantCulture)}-{part:000}{End}");

    public static List<LogArchive> List(string folder)
    {
        List<LogArchive> found = [];
        foreach (FileInfo file in new DirectoryInfo(folder).EnumerateFiles(Start + "*" + End))
        {
            string[] parts = file.Name.EndsWith(End, StringComparison.Ordinal) ? file.Name[Start.Length..^End.Length].Split('-') : [];
            if (parts.Length == 4
                && DateOnly.TryParseExact(string.Join('-', parts[..3]), DayForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
                && int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int part)
                && file.Name == NameOf(day, part))
            {
                found.Add(new LogArchive(file.Name, day, part, file.Length));
            }
        }

        return [.. found.OrderBy(static one => one.Day).ThenBy(static one => one.Part)];
    }

    public static string Link(string name, byte[] chain) => $"after {name}, chain {Convert.ToHexString(chain)}";
}
