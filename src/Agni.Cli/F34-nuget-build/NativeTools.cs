using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Agni.Cli;

internal static class NativeTools
{
    private static readonly string[] LinuxFolders = ["/usr/local/sbin", "/usr/local/bin", "/usr/sbin", "/usr/bin", "/sbin", "/bin"];

    private static readonly string[] MacFolders = ["/usr/bin", "/bin", "/usr/sbin", "/sbin"];

    private static readonly UTF8Encoding Utf8NoMark = new(false, false);

    public static string Processor => RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

    public static string ThisSystem => (OperatingSystem.IsWindows() ? "win-" : OperatingSystem.IsMacOS() ? "osx-" : IsMusl ? "linux-musl-" : "linux-") + Processor;

    private static bool IsMusl => RuntimeInformation.RuntimeIdentifier.Contains("musl", StringComparison.Ordinal)
        || RuntimeInformation.RuntimeIdentifier.StartsWith("alpine", StringComparison.Ordinal);

    public static string PackageFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");

    private static string SystemPath => OperatingSystem.IsWindows()
        ? string.Join(';', Environment.SystemDirectory, Path.Combine(Environment.SystemDirectory, "Wbem"),
            Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0"), Environment.GetFolderPath(Environment.SpecialFolder.Windows))
        : string.Join(':', OperatingSystem.IsMacOS() ? MacFolders : LinuxFolders);

    public static Dictionary<string, string> CleanEnvironment(string home, string temporary)
    {
        var clean = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = SystemPath,
            ["NUGET_PACKAGES"] = PackageFolder,
            ["NUGET_CERT_REVOCATION_MODE"] = "online",
            ["DOTNET_CLI_HOME"] = home,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1",
            ["DOTNET_NOLOGO"] = "1",
            ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1",
            ["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false",
            ["DOTNET_ADD_GLOBAL_TOOLS_TO_PATH"] = "false",
            ["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1",
            ["DOTNET_CLI_UI_LANGUAGE"] = "en",
            ["MSBUILDDISABLENODEREUSE"] = "1",
        };
        foreach (string name in new[] { "HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY", "http_proxy", "https_proxy", "no_proxy" })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                clean[name] = value;
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            clean["HOME"] = home;
            clean["TMPDIR"] = temporary;
            clean["LANG"] = OperatingSystem.IsMacOS() ? "en_US.UTF-8" : "C.UTF-8";
            return clean;
        }

        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        clean["OS"] = "Windows_NT";
        clean["SystemRoot"] = windows;
        clean["windir"] = windows;
        clean["SystemDrive"] = Path.GetPathRoot(windows)!.TrimEnd('\\');
        clean["ComSpec"] = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        clean["PATHEXT"] = ".COM;.EXE;.BAT;.CMD";
        clean["TEMP"] = temporary;
        clean["TMP"] = temporary;
        clean["USERPROFILE"] = home;
        clean["APPDATA"] = home;
        clean["LOCALAPPDATA"] = home;
        clean["ProgramData"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        clean["ProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        clean["ProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        clean["ProgramW6432"] = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        clean["CommonProgramFiles"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        clean["CommonProgramFiles(x86)"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86);
        clean["CommonProgramW6432"] = Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles);
        clean["PROCESSOR_ARCHITECTURE"] = RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "ARM64" : "AMD64";
        clean["VSLANG"] = "1033";
        clean["VSCMD_SKIP_SENDTELEMETRY"] = "1";
        return clean;
    }

    public static async Task<string?> MissingAsync(string folder, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            string finder = Path.Combine(environment["ProgramFiles(x86)"], "Microsoft Visual Studio", "Installer", "vswhere.exe");
            string part = Processor == "arm64" ? "Microsoft.VisualStudio.Component.VC.Tools.ARM64" : "Microsoft.VisualStudio.Component.VC.Tools.x86.x64";
            return File.Exists(finder) && HasWindowsLibraries(environment["ProgramFiles(x86)"])
                && await RunAsync(finder, ["-latest", "-prerelease", "-products", "*", "-requires", part, "-property", "installationPath"], folder, environment, cancellationToken).ConfigureAwait(false) is (0, { } found)
                && found.Trim().Length > 0
                ? null
                : Advice("windows", Processor);
        }

        if (OperatingSystem.IsMacOS())
        {
            return await RunAsync("/usr/bin/xcode-select", ["-p"], folder, environment, cancellationToken).ConfigureAwait(false) is (0, _)
                && await RunAsync("/usr/bin/xcrun", ["--find", "clang"], folder, environment, cancellationToken).ConfigureAwait(false) is (0, _)
                ? null
                : Advice("mac", Processor);
        }

        string? compiler = Tool("clang") ?? Tool("gcc");
        if (compiler is not null && Tool("ld") is not null
            && await RunAsync(compiler, ["-print-file-name=crt1.o"], folder, environment, cancellationToken).ConfigureAwait(false) is (0, { } start)
            && Path.IsPathRooted(start.Trim()) && File.Exists(start.Trim()))
        {
            return null;
        }

        return Advice(await DistributionAsync(cancellationToken).ConfigureAwait(false), Processor);
    }

    public static string Advice(string system, string processor)
    {
        const string start = "Agni needs this system's linker to make a program, and it is not installed. ";
        const string end = " Then run agni build again.";
        string part = processor == "arm64" ? "Microsoft.VisualStudio.Component.VC.Tools.ARM64" : "Microsoft.VisualStudio.Component.VC.Tools.x86.x64";
        string? command = system switch
        {
            "windows" => "Install \"Build Tools for Visual Studio\" from https://visualstudio.microsoft.com/downloads/ and choose \"Desktop development with C++\" while installing. In a terminal: winget install Microsoft.VisualStudio.BuildTools --override \"--wait --passive --add "
                + part + " --add Microsoft.VisualStudio.Workload.VCTools --includeRecommended\".",
            "mac" => "Run this in a terminal: xcode-select --install.",
            "debian" => "Run this in a terminal: sudo apt install gcc libc6-dev.",
            "fedora" => "Run this in a terminal: sudo dnf install gcc glibc-devel.",
            "suse" => "Run this in a terminal: sudo zypper install gcc glibc-devel.",
            "arch" => "Run this in a terminal: sudo pacman -S gcc.",
            "alpine" => "Run this in a terminal: sudo apk add build-base.",
            _ => "Install the C compiler gcc, with its linker and the C library files for developers, from your system's own packages.",
        };
        return start + command + end;
    }

    internal static string Distribution(string release)
    {
        string[] names = [.. release.ReplaceLineEndings("\n").Split('\n')
            .Where(static line => line.StartsWith("ID=", StringComparison.Ordinal) || line.StartsWith("ID_LIKE=", StringComparison.Ordinal))
            .SelectMany(static line => line[(line.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim('"', '\'').Split(' ', StringSplitOptions.RemoveEmptyEntries))];
        return names.Any(static n => n is "debian" or "ubuntu") ? "debian"
            : names.Any(static n => n is "fedora" or "rhel" or "centos") ? "fedora"
            : names.Any(static n => n is "suse" or "opensuse" or "sles") ? "suse"
            : names.Contains("arch", StringComparer.Ordinal) ? "arch"
            : names.Contains("alpine", StringComparer.Ordinal) ? "alpine"
            : "other";
    }

    private static async Task<string> DistributionAsync(CancellationToken cancellationToken)
    {
        try
        {
            return Distribution(await File.ReadAllTextAsync("/etc/os-release", cancellationToken).ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return "other";
        }
    }

    private static string? Tool(string name) => LinuxFolders.Select(folder => Path.Combine(folder, name)).FirstOrDefault(File.Exists);

    private static bool HasWindowsLibraries(string programs)
    {
        string folder = Path.Combine(programs, "Windows Kits", "10", "Lib");
        return Directory.Exists(folder) && Directory.EnumerateDirectories(folder).Any(version => File.Exists(Path.Combine(version, "um", Processor, "kernel32.lib")));
    }

    public static async Task<(int ExitCode, string Output)> RunAsync(string program, IReadOnlyList<string> arguments, string folder,
        IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(program)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = folder,
            StandardOutputEncoding = Utf8NoMark,
            StandardErrorEncoding = Utf8NoMark,
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment.Clear();
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        using var process = new Process { StartInfo = start };
        try
        {
            process.Start();
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            return (-1, exception.Message);
        }

        void StopOnExit(object? sender, EventArgs e) => Stop(process);
        AppDomain.CurrentDomain.ProcessExit += StopOnExit;
        try
        {
            process.StandardInput.Close();
            Task<string> output = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
            Task<string> error = process.StandardError.ReadToEndAsync(CancellationToken.None);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                Stop(process);
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }

            return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
        }
        finally
        {
            AppDomain.CurrentDomain.ProcessExit -= StopOnExit;
        }
    }

    private static void Stop(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception)
        {
            return;
        }
    }
}
