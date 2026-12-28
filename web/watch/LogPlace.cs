using System.Text;

namespace AgniWatch;

public static class LogPlace
{
    private const string Usual = "logs";
    private const string Setting = "log_folder";
    private const int Largest = 64 * 1024;

    public static string Find(string websiteFolder)
    {
        FileInfo settings = new(Path.Combine(websiteFolder, "web.settings"));
        if (!settings.Exists || settings.Length > Largest)
        {
            return Usual;
        }

        string[] lines;
        try
        {
            lines = File.ReadAllLines(settings.FullName, Encoding.UTF8);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            return Usual;
        }

        foreach (string line in lines)
        {
            if (line.Split('=', 2, StringSplitOptions.TrimEntries) is [Setting, { Length: > 0 } folder])
            {
                return folder.Replace('\\', Path.DirectorySeparatorChar);
            }
        }

        return Usual;
    }
}
