using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Agni.Cli;

internal static class InternalError
{
    public const string TestHookVariable = "AGNI_TEST_INTERNAL_ERROR";

    private const int LongestReason = 200;

    public static void ThrowIfTestHookIsSet()
    {
        string? hook = Environment.GetEnvironmentVariable(TestHookVariable);
        if (!string.IsNullOrEmpty(hook))
        {
            throw new InvalidOperationException("test hook " + TestHookVariable + " asked for an internal error: " + hook);
        }
    }

    public static async Task<int> ReportAsync(
        Exception exception,
        IReadOnlyList<string> args,
        string? command,
        bool asJson,
        TextWriter output,
        TextWriter error)
    {
        string reason = Reason(exception);
        string message = "agni has a bug (internal error): " + reason + ". Please report it.";
        (string? detailsPath, string? saveProblem) = SaveDetails(exception, args);
        string where = detailsPath is not null
            ? "The full details were saved to " + detailsPath + "."
            : "The full details could not be saved: " + saveProblem;
        try
        {
            if (asJson)
            {
                string json = AgniCommandLine.Json(command, w =>
                {
                    w.WriteBoolean("ok", false);
                    w.WriteString("status", "internal-error");
                    w.WriteString("message", message);
                    if (detailsPath is not null)
                    {
                        w.WriteString("details", detailsPath);
                    }
                    else
                    {
                        w.WriteNull("details");
                    }

                    w.WriteNumber("exitCode", ExitCodes.InternalError);
                });
                await output.WriteAsync((json + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                await error.WriteAsync((message + "\n" + where + "\n").AsMemory(), CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            return ExitCodes.InternalError;
        }

        return ExitCodes.InternalError;
    }

    internal static string Reason(Exception exception)
    {
        string text = exception.Message;
        int lineEnd = text.IndexOfAny(['\r', '\n']);
        if (lineEnd >= 0)
        {
            text = text[..lineEnd];
        }

        text = text.Trim().TrimEnd('.');
        if (text.Length > LongestReason)
        {
            text = text[..LongestReason].TrimEnd() + "...";
        }

        string name = exception.GetType().Name;
        return text.Length == 0 ? name : name + ": " + text;
    }

    private static (string? Path, string? Problem) SaveDetails(Exception exception, IReadOnlyList<string> args)
    {
        try
        {
            string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            string name = string.Create(CultureInfo.InvariantCulture, $"agni-internal-error-{stamp}-{Environment.ProcessId}.txt");
            string path = Path.Combine(Path.GetTempPath(), name);
            var text = new StringBuilder();
            text.Append("agni ").Append(AgniCommandLine.Version).Append('\n');
            text.Append(".NET ").Append(Environment.Version.ToString()).Append('\n');
            text.Append("System ").Append(RuntimeInformation.OSDescription).Append(' ').Append(RuntimeInformation.OSArchitecture.ToString()).Append('\n');
            text.Append("Command line: agni");
            foreach (string arg in args)
            {
                text.Append(' ').Append(arg);
            }

            text.Append("\n\n").Append(exception.ToString().ReplaceLineEndings("\n")).Append('\n');
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return (path, null);
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return (null, Reason(problem) + ".");
        }
    }
}
