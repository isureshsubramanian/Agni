using System.Text;
using System.Text.Json;
using Agni.Lock;

namespace Agni.Cli;

internal static class FailureFeedback
{
    public const int StopExitCode = 70;

    public static async Task<ReReviewFlag?> AfterRunAsync(
        string sourcePath, int exitCode, string programError, bool json, TextWriter error, CancellationToken cancellationToken)
    {
        if (exitCode != StopExitCode)
        {
            return null;
        }

        ReReviewFlag? flag = await ReReviewFile.FlagStopAsync(sourcePath, programError, cancellationToken).ConfigureAwait(false);
        if (flag is not null && !json)
        {
            await error.WriteLineAsync(Note(sourcePath, flag).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return flag;
    }

    public static string Note(string sourcePath, ReReviewFlag flag)
    {
        ArgumentNullException.ThrowIfNull(flag);
        string baseline = Path.GetFileName(Baseline.PathFor(sourcePath));
        return $"The promise '{flag.Promise}' of {flag.Function} is flagged for re-review in {baseline}. "
            + $"'agni audit {sourcePath}' lists it; only a person clears it, by approving with 'agni contracts {sourcePath} --approve'.";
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
