using System.Diagnostics;
using System.Text;
using AgniWatch;

namespace AgniWeb.Tests.Secrets;

internal sealed class SecretTestFolder : IDisposable
{
    public SecretTestFolder(string? folder = null)
    {
        Folder = folder ?? System.IO.Path.Combine(System.IO.Path.GetTempPath(), "agni-f81-" + Guid.NewGuid().ToString("N"));
        LogFile.MakeFolder(Folder);
    }

    public string Folder { get; }
    public string Path => System.IO.Path.Combine(Folder, "web.secrets");

    public void Dispose() => Directory.Delete(Folder, recursive: true);

    public Task WriteAsync(string text, CancellationToken cancellationToken) =>
        WriteAsync(Path, Encoding.UTF8.GetBytes(text), cancellationToken);

    public static async Task WriteAsync(string path, byte[] bytes, CancellationToken cancellationToken)
    {
        await using FileStream file = LogFile.CreatePrivate(path, new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.Write, Options = FileOptions.Asynchronous,
        });
        await file.WriteAsync(bytes, cancellationToken);
    }

    public async Task<int> GitAsync(string[] args, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new("git") { WorkingDirectory = Folder, UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = System.IO.Path.Combine(Folder, "no-global-config");
        using Process process = Process.Start(start) ?? throw new InvalidOperationException("Git could not start.");
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    public static async Task<int> RunAsync(string command, string[] args, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(command) { UseShellExecute = false };
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The test command could not start.");
        await child.WaitForExitAsync(cancellationToken);
        return child.ExitCode;
    }

    public static async Task<bool> ChildHasNoSecretAsync(string variable, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new(OperatingSystem.IsWindows() ? "cmd.exe" : "/usr/bin/printenv")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
        };
        foreach (string arg in OperatingSystem.IsWindows()
            ? new[] { "/d", "/c", $"if defined {variable} (exit 1) else (exit 0)" }
            : new[] { variable })
        {
            start.ArgumentList.Add(arg);
        }

        using Process child = Process.Start(start) ?? throw new InvalidOperationException("The test child could not start.");
        string output = await child.StandardOutput.ReadToEndAsync(cancellationToken);
        await child.WaitForExitAsync(cancellationToken);
        return output.Length == 0 && child.ExitCode == (OperatingSystem.IsWindows() ? 0 : 1);
    }
}
