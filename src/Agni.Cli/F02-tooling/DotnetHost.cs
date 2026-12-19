namespace Agni.Cli;

internal static class DotnetHost
{
    private static string ExecutableName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static string? Root()
    {
        string? fromHost = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(fromHost) && File.Exists(fromHost))
        {
            return Path.GetDirectoryName(fromHost);
        }

        string? directory = Path.GetDirectoryName(typeof(object).Assembly.Location);
        for (int i = 0; i < 3 && directory is not null; i++)
        {
            directory = Path.GetDirectoryName(directory);
        }

        if (directory is not null && Directory.Exists(Path.Combine(directory, "packs")))
        {
            return directory;
        }

        string? fromEnvironment = Environment.GetEnvironmentVariable("DOTNET_ROOT");
        return !string.IsNullOrEmpty(fromEnvironment) && Directory.Exists(fromEnvironment) ? fromEnvironment : directory;
    }

    public static string Executable(string? root)
    {
        if (root is not null)
        {
            string candidate = Path.Combine(root, ExecutableName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return ExecutableName;
    }
}
