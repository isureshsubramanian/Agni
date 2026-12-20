using System.Diagnostics;
using System.Globalization;
using Agni.Obligations;

namespace Agni.Cli;

public sealed class VerifyProgress
{
    public static TimeSpan Wait { get; } = TimeSpan.FromSeconds(2);

    public static TimeSpan Every { get; } = TimeSpan.FromMilliseconds(250);

    public const string BoundedStage = "bounded pass: ";

    public const string SolverNote = " (algebra solver)";

    private readonly TextWriter writer;

    private readonly Func<TimeSpan> clock;

    private readonly TimeSpan wait;

    private readonly TimeSpan every;

    private readonly System.Threading.Lock gate = new();

    private TimeSpan? last;

    private int width;

    public VerifyProgress(TextWriter writer, Func<TimeSpan> clock, TimeSpan wait, TimeSpan every)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(clock);
        this.writer = writer;
        this.clock = clock;
        this.wait = wait;
        this.every = every;
    }

    public bool Shown => width > 0;

    public static VerifyProgress? ForTerminal(TextWriter error, bool json)
    {
        if (json || !ReferenceEquals(error, Console.Error) || Console.IsErrorRedirected)
        {
            return null;
        }

        var watch = Stopwatch.StartNew();
        return new VerifyProgress(error, () => watch.Elapsed, Wait, Every);
    }

    public static string Line(string stage, ProofProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{stage}checked {progress.Done} of {progress.Total} {(progress.Total == 1 ? "check" : "checks")}{(progress.Solving ? SolverNote : string.Empty)}...");
    }

    public void Report(string stage, ProofProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        TimeSpan now = clock();
        lock (gate)
        {
            if (now < wait || (last is { } before && now - before < every))
            {
                return;
            }

            last = now;
            string line = Line(stage, progress);
            writer.Write("\r" + line.PadRight(width));
            writer.Flush();
            width = Math.Max(width, line.Length);
        }
    }

    public void Finish()
    {
        lock (gate)
        {
            if (width == 0)
            {
                return;
            }

            writer.Write("\r" + new string(' ', width) + "\r");
            writer.Flush();
            width = 0;
        }
    }
}
