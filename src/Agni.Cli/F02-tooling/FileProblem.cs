using Agni.Diagnostics;

namespace Agni.Cli;

internal static class FileProblem
{
    public static FileWriteException? Find(Exception exception)
    {
        for (Exception? current = exception; current is not null; current = current.InnerException)
        {
            if (current is FileWriteException problem)
            {
                return problem;
            }

            if (current is AggregateException { InnerExceptions.Count: 1 } single)
            {
                return Find(single.InnerExceptions[0]);
            }
        }

        return null;
    }

    public static string Shown(string path)
    {
        if (path.Length == 0)
        {
            return path;
        }

        try
        {
            string relative = ShownPaths.Relative(Path.GetFullPath(path));
            return relative.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relative) ? ShownPaths.Full(path) : relative;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return ShownPaths.Slashes(path);
        }
    }

    public static string NotWritten(string path, Exception exception) =>
        "'" + Shown(path) + "' could not be written: " + FileWriteException.Reason(exception);

    public static string Message(FileWriteException problem)
    {
        string what = problem.Target.Length == 0 ? "a file it needs" : "'" + Shown(problem.Target) + "'";
        if (problem.InnerException is SourceWriteLock.SourceBusyException)
        {
            return "agni could not write " + what + " because " + problem.Message + ".";
        }

        if (problem.Target == Path.GetTempPath() && !Directory.Exists(problem.Target))
        {
            return "agni could not write " + what + ", so the command stopped: " + problem.Message + ".";
        }

        string advice = problem.ReadOnly
            ? "Make that folder and its files writable, or run the command in a folder agni can write to"
            : "If another program is using it, run the command again when that one has finished";
        return "agni could not write " + what + ", so the command stopped: " + problem.Message.TrimEnd('.') + ". " + advice + ".";
    }

    public static async Task<int> ReportAsync(FileWriteException problem, string? command, bool asJson, bool msbuild, TextWriter output, TextWriter error)
    {
        string message = Message(problem);
        string code = DiagnosticCodes.FileNotWritten.Code;
        try
        {
            if (asJson)
            {
                string json = AgniCommandLine.FailureJson(command, "not-written", message, ExitCodes.Usage,
                    w => w.WriteString("code", code));
                await output.WriteAsync((json + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                string line = msbuild ? "agni : error " + code + ": " + message : "error " + code + ": " + message;
                await error.WriteAsync((line + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            return ExitCodes.Usage;
        }

        return ExitCodes.Usage;
    }
}
