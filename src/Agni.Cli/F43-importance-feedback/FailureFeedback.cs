using System.Text;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;

namespace Agni.Cli;

internal static class FailureFeedback
{
    public const int StopExitCode = 70;

    public static async Task<(ReReviewFlag? Flag, Diagnostic? Error)> AfterRunAsync(
        string sourcePath, CheckedProgram? modules, int exitCode, string programError, bool json, TextWriter error, CancellationToken cancellationToken)
    {
        if (exitCode != StopExitCode)
        {
            return (null, null);
        }

        if (modules is null)
        {
            return await FlagAsync(sourcePath, module: null, programError, json, error, cancellationToken).ConfigureAwait(false);
        }

        Diagnostic? firstError = null;
        foreach ((string module, CheckedFile file) in modules.Files)
        {
            (ReReviewFlag? flag, Diagnostic? problem) = await FlagAsync(file.Tree.File.Path, module, programError, json, error, cancellationToken).ConfigureAwait(false);
            firstError ??= problem;
            if (flag is not null)
            {
                return (flag, firstError);
            }
        }

        return (null, firstError);
    }

    private static async Task<(ReReviewFlag? Flag, Diagnostic? Error)> FlagAsync(
        string path, string? module, string programError, bool json, TextWriter error, CancellationToken cancellationToken)
    {
        ReReviewWriteResult result = await ReReviewFile.RecordStopAsync(path, programError, module, cancellationToken).ConfigureAwait(false);
        if (result.Problem is not null)
        {
            var diagnostic = new Diagnostic(
                DiagnosticCodes.BaselineUnreadable.Code,
                Severity.Error,
                result.Problem,
                new SourceLocation(new SourceFile(path, string.Empty), new TextSpan(0, 0)));
            if (!json)
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, [diagnostic], [], cancellationToken).ConfigureAwait(false);
            }

            return (null, diagnostic);
        }

        ReReviewFlag? flag = result.Flag;
        if (flag is not null && !json)
        {
            await error.WriteLineAsync(Note(path, flag).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return (flag is null ? null : flag with { File = path }, null);
    }

    public static string Note(string sourcePath, ReReviewFlag flag)
    {
        ArgumentNullException.ThrowIfNull(flag);
        string baseline = Path.GetFileName(Baseline.PathFor(sourcePath));
        return $"The promise '{flag.Promise}' of {flag.Function} is flagged for re-review in {ShownPaths.Slashes(baseline)}. "
            + $"'agni audit {ShownPaths.Slashes(sourcePath)}' lists it; only a person clears it, with 'agni contracts {ShownPaths.Slashes(sourcePath)} --clear {flag.Function}'.";
    }

    public static void WriteFlag(Utf8JsonWriter writer, ReReviewFlag? flag)
    {
        ArgumentNullException.ThrowIfNull(writer);
        if (flag is null)
        {
            writer.WriteNull("reReview");
            return;
        }

        writer.WriteStartObject("reReview");
        WriteFields(writer, flag);
        writer.WriteEndObject();
    }

    public static void WriteFields(Utf8JsonWriter writer, ReReviewFlag flag)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(flag);
        if (flag.File is { } file)
        {
            writer.WriteString("file", ShownPaths.Source(file));
        }

        writer.WriteString("function", flag.Function);
        writer.WriteString("promise", flag.Promise);
        writer.WriteString("stop", flag.Stop);
    }

    internal sealed class TailWriter(TextWriter inner) : TextWriter
    {
        private const int Keep = 16 * 1024;

        private readonly StringBuilder _tail = new();

        public override Encoding Encoding => inner.Encoding;

        public string Tail => _tail.ToString();

        public override void Write(char value)
        {
            inner.Write(value);
            Remember([value]);
        }

        public override async Task WriteAsync(ReadOnlyMemory<char> buffer, CancellationToken cancellationToken = default)
        {
            await inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
            Remember(buffer.Span);
        }

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        private void Remember(ReadOnlySpan<char> text)
        {
            lock (_tail)
            {
                _tail.Append(text);
                if (_tail.Length > Keep)
                {
                    _tail.Remove(0, _tail.Length - Keep);
                }
            }
        }
    }
}
