using System.Diagnostics;
using System.Text;
using Agni.Cli;
using Agni.TestRunner;

namespace Agni.Web.Tests.Routes;

internal static class ApprovalKit
{
    public const string ShopProject = "name = \"shop\"\n\n[web]\n";

    public const string Person = "Pat Reviewer";

    public static string Part(string name) => RouteCode.Part("approvals", name);

    public static async Task<string> FolderAsync(string name, string project, IReadOnlyList<string> files, string sample, CancellationToken cancellationToken)
    {
        string folder = RouteCode.Folder(name);
        await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"), project, cancellationToken).ConfigureAwait(false);
        foreach (string file in files)
        {
            await File.WriteAllTextAsync(Path.Combine(folder, file), Part(sample + " " + file), cancellationToken).ConfigureAwait(false);
        }

        return folder;
    }

    public static async Task<(int Exit, string Output, string Shown)> InProcessAsync(
        string folder, string? person, CancellationToken cancellationToken, params string[] arguments)
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var error = new StringWriter { NewLine = "\n" };
        using var terminal = new StringReader(person ?? string.Empty);
        PersonAtTerminal.GivenInProcess.Value = terminal;
        try
        {
            string[] args = [arguments[0], Path.Combine(folder, arguments[1]), .. arguments[2..]];
            int exit = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
            return (exit, output.ToString(), error.ToString());
        }
        finally
        {
            PersonAtTerminal.GivenInProcess.Value = null;
        }
    }

    public static async Task ApproveAsync(string folder, string file, CancellationToken cancellationToken)
    {
        (int exit, string output, string shown) = await InProcessAsync(folder, "yes\n", cancellationToken, "contracts", file, "--approve", "--by", Person)
            .ConfigureAwait(false);
        Check.Equal(0, exit, "a person approves " + file + "\n" + output + shown);
    }

    public static int Unapproved(string shown) => shown.Split("error AGNI3895:").Length - 1;

    public static string Baseline(string folder, string file = "main.agni") => Path.Combine(folder, Path.ChangeExtension(file, null) + ".baseline.json");

    public static async Task<(int Exit, string Output)> PipedAsync(
        string folder, IReadOnlyList<string> arguments, string input, IReadOnlyDictionary<string, string> environment, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(ProcessRun.DotnetPath())
        {
            WorkingDirectory = folder,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        start.ArgumentList.Add(typeof(ProjectFileReader).Assembly.Location);
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["TMPDIR"] = folder;
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }

        using Process process = Process.Start(start) ?? throw new CheckFailedException("agni could not be started.");
        try
        {
            Task<string> output = process.StandardOutput.ReadToEndAsync(cancellationToken);
            Task<string> error = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.StandardInput.WriteAsync(input.AsMemory(), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return (process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw;
        }
    }

    public static void Remove(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }
}
