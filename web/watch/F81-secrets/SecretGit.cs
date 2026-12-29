using System.ComponentModel;
using System.Diagnostics;

namespace AgniWatch;

internal static class SecretGit
{
    private const string Refused = "Git could not confirm that web.secrets is ignored and untracked. Add an exact .gitignore rule, remove the file from Git tracking, or use environment variables.";

    public static async Task CheckAsync(string folder, string file, TimeProvider clock, CancellationToken cancellationToken)
    {
        string? root = FindRoot(folder);
        if (root is null)
        {
            return;
        }

        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5), clock);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            string path = Path.Combine(folder, file);
            bool plain = false;
            for (DirectoryInfo? current = new(folder); current is not null; current = current.Parent)
            {
                string relative = Path.GetRelativePath(current.FullName, path).Replace(Path.DirectorySeparatorChar, '/');
                plain |= await HasPlainRuleAsync(current.FullName, file, relative, stop.Token).ConfigureAwait(false);
                if (current.FullName == root)
                {
                    break;
                }
            }

            if (plain && await ConfirmsIgnoreAsync(folder, file, stop.Token).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SecretProblem(Refused);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or ArgumentException or Win32Exception
            or InvalidOperationException)
        {
            throw new SecretProblem(Refused);
        }

        throw new SecretProblem(Refused);
    }

    private static string? FindRoot(string folder)
    {
        for (DirectoryInfo? current = new(folder); current is not null; current = current.Parent)
        {
            if (SecretSource.Attributes(Path.Combine(current.FullName, ".git")) is { } marker)
            {
                if (SecretSource.IsLink(marker))
                {
                    throw new SecretProblem(Refused);
                }

                return current.FullName;
            }
        }

        return null;
    }

    private static async Task<bool> HasPlainRuleAsync(string folder, string file, string relative, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, ".gitignore");
        if (SecretSource.Attributes(path) is not { } attributes)
        {
            return false;
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.Device | FileAttributes.ReparsePoint)) != 0)
        {
            throw new SecretProblem(Refused);
        }

        await using FileStream input = OperatingSystem.IsWindows()
            ? new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, FileOptions.Asynchronous)
            : SecretFileHandle.OpenUnix(path);
        if (!input.CanSeek)
        {
            throw new SecretProblem(Refused);
        }

        byte[] bytes = new byte[SecretSource.MostFileBytes + 1];
        int count = await input.ReadAtLeastAsync(bytes, bytes.Length, false, cancellationToken).ConfigureAwait(false);
        if (count == bytes.Length)
        {
            throw new SecretProblem(Refused);
        }

        using StringReader rules = new(SecretEntry.Utf8.GetString(bytes, 0, count));
        while (rules.ReadLine() is { } rule)
        {
            if (rule == file || rule == relative || rule == "/" + relative)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> ConfirmsIgnoreAsync(string folder, string file, CancellationToken cancellationToken)
    {
        ProcessStartInfo start = new("git")
        {
            WorkingDirectory = folder, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string name in start.Environment.Keys.Where(name => name.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            start.Environment.Remove(name);
        }

        string empty = OperatingSystem.IsWindows() ? "NUL" : "/dev/null";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = empty;
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";

        foreach (string arg in new[] { "--no-optional-locks", "-c", "core.fsmonitor=false", "-c", "core.excludesFile=" + empty,
            "check-ignore", "--quiet", "--", file })
        {
            start.ArgumentList.Add(arg);
        }

        using Process git = Process.Start(start) ?? throw new SecretProblem(Refused);
        try
        {
            await Task.WhenAll(git.StandardOutput.BaseStream.CopyToAsync(Stream.Null, cancellationToken),
                git.StandardError.BaseStream.CopyToAsync(Stream.Null, cancellationToken),
                git.WaitForExitAsync(cancellationToken)).ConfigureAwait(false);
            return git.ExitCode == 0;
        }
        finally
        {
            if (!git.HasExited)
            {
                git.Kill();
            }
        }
    }
}
