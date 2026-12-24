namespace Agni.Cli;

internal static class DotnetHost
{
    private static string ExecutableName => OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet";

    public static string? Root()
    {
        string? host = ConfiguredHost();
        if (host is not null && Path.GetDirectoryName(host) is { } hostDirectory
            && Directory.Exists(Path.Combine(hostDirectory, "packs")))
        {
            return hostDirectory;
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
        if (ConfiguredHost() is { } host)
        {
            return host;
        }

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

    private static string? ConfiguredHost()
    {
        string? host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        return !string.IsNullOrEmpty(host) && File.Exists(host) ? Path.GetFullPath(host) : null;
    }
}
