using System.Globalization;
using AgniWatch.Live;

namespace AgniWatch.Reader;

internal sealed class LiveAnswers(Wording wording, DateTimeOffset now)
{
    private const int BarLength = 20;
    private const int MostRows = 10;
    private const int MostSlow = 20;
    private static readonly TimeSpan Silent = TimeSpan.FromSeconds(6);
    private const int FewFailures = 3;

    public LogAnswer Parts(LiveFolder folder)
    {
        LiveState? state = folder.ReadState();
        return folder.Problem.Length > 0 ? Unreadable(folder.Problem)
            : state is null ? Now(folder)
            : new LogAnswer("What each part of the website did since its start", true,
            [
                new AnswerPart("", ["part", "times", "refused", "average", "slowest"],
                    [.. state.Steps.Take(MostSlow).Select(static one => (IReadOnlyList<AnswerCell>)
                        [Wording.Foreign(LogText.Show(one.Name)), Wording.Cell(one.Times), Wording.Cell(one.Refused), new(Time(one.Milliseconds / Math.Max(1, one.Times))), new(Time(one.Slowest))])]),
            ], [$"The website wrote this at {wording.Time(state.Time)}."])
            { Gaps = Doubts(state), Good = "" };
    }

    public string[] Doubts(LiveState state) =>
        ComputerClock.IsAhead(state.Time, now) ? [Future(state)]
        : state.Stopped || now - state.Time < Silent ? []
        : [$"The website's last sign of life was at {wording.Time(state.Time)}. What it did later is not known."];

    private string Future(LiveState state) =>
        $"The live file says {wording.Time(state.Time)}, which is in the future. A clock is wrong, or somebody changed the file.";

    public LogAnswer Now(LiveFolder folder)
    {
        LiveState? state = folder.ReadState();
        if (folder.Problem.Length > 0 || state is not null && ComputerClock.IsAhead(state.Time, now))
        {
            return Unreadable(state is null ? folder.Problem : Future(state));
        }

        if (state is null)
        {
            return new LogAnswer("The website has not left a sign of life here yet.", false, [], ["Start the website first, or name its log folder with --log."]) { Good = "" };
        }

        bool failing = state.FiveMinutes.Failed >= FewFailures && 10 * state.FiveMinutes.Failed >= state.FiveMinutes.Judged + state.FiveMinutes.Failed;
        bool alive = !state.Stopped && now - state.Time < Silent;
        string title = state.Stopped ? $"The website was stopped at {wording.Time(state.Time)}."
            : !alive ? $"The website does not run, or it hangs. Its last sign of life was at {wording.Time(state.Time)}."
            : state.Healthy && failing ? "The website runs, but many requests FAIL."
            : state.Healthy ? "The website works."
            : "The website runs, but it does NOT answer its own visit.";
        LiveCount five = state.FiveMinutes;
        return new LogAnswer(title, alive && state.Healthy && !failing,
            [
                Wording.Facts("",
                    ("Seen at", new(wording.Time(state.Time))),
                    ("Running since", new(ComputerClock.IsAhead(state.Started, now) ? "not known, the clock was set back since then" : wording.Time(state.Started))),
                    ("Version", Wording.Foreign(LogText.Show(state.Version))),
                    ("Planned speed", new(Speed(state, five)))),
                new AnswerPart("Requests", ["", "requests", "refused", "failed", "average", "slowest"],
                    [Row("last minute", state.Minute), Row("last 5 minutes", five), Row("since the start", state.All)]),
                new AnswerPart("How full", ["", "now", "at most", ""], [.. state.Gauges.Take(MostRows).Select(Gauge)]),
                new AnswerPart(state.Addresses.Count(static one => one.Minute.Requests > 0) > MostRows ? $"The {MostRows} busiest addresses in the last minute" : "Addresses in the last minute", ["", "requests", "refused", "failed", "average", "slowest"],
                    [.. state.Addresses.Where(static one => one.Minute.Requests > 0).Take(MostRows).Select(static one => Row(one.Name, one.Minute, foreign: true))]),
            ], [])
        { Good = "" };
    }

    public LogAnswer Slow(LiveFolder folder)
    {
        LiveTrace[] traces = folder.ReadTraces();
        if (folder.Problem.Length > 0)
        {
            return Unreadable(folder.Problem);
        }

        LiveState? state = folder.ReadState();
        string[] gaps = state is null ? [folder.Problem.Length > 0 ? folder.Problem : "The website has not left a sign of life here."] : Doubts(state);
        if (traces.Length == 0)
        {
            bool counted = state?.All is { } all && all.Failed + all.Late > 0;
            return new LogAnswer("No slow or failed requests are kept.", false, [], [])
            {
                NotKnown = "Whether there were slow or failed requests is not known.",
                Gaps = counted ? [.. gaps, "The website counted slow or failed requests, but their list, live/slow.json, is missing."] : gaps, Good = "",
            };
        }

        if (traces.Any(one => ComputerClock.IsAhead(one.Time, now)))
        {
            gaps = [.. gaps, "Some of these times are in the future. The clock of this computer was wrong then, or it is wrong now."];
        }

        return new LogAnswer("The newest slow and failed requests", true,
            [
                new AnswerPart("", ["time", "request", "answer", "took", "longest part", "address"],
                    [.. traces.TakeLast(MostSlow).Reverse().Select(one => (IReadOnlyList<AnswerCell>)
                        [new(wording.Time(one.Time)), Wording.Foreign(LogText.Show(one.Request)), Wording.Cell(one.Status), new(Time(one.Milliseconds)), Wording.Foreign(Longest(one)), Wording.Foreign(LogText.Show(one.Address))])]),
            ], [$"Shown are the newest {MostSlow}. At most 50 slow and 50 failed requests are kept. Ask for one of them with agniwatch number."])
        { Gaps = gaps, Good = "" };
    }

    private static LogAnswer Unreadable(string problem) =>
        new("The live view cannot be read. This says nothing about the website itself.", false, [], []) { Damage = [problem], Good = "" };

    public static AnswerPart Trace(LiveTrace trace) => new("Where the time went", ["", ""],
        [.. trace.Parts.Take(MostSlow).Select(static one => (IReadOnlyList<AnswerCell>)[Wording.Foreign(LogText.Show(one.Name)), new(Time(one.Milliseconds))])]);

    private static string Longest(LiveTrace trace) => trace.Parts.MaxBy(static one => one.Milliseconds) is { } part ? $"{LogText.Show(part.Name)}, {Time(part.Milliseconds)}" : "";

    private static string Speed(LiveState state, LiveCount count)
    {
        string planned = $"{state.Target.Percent} of 100 answers within {state.Target.Milliseconds} ms";
        return count.Judged == 0 ? $"{planned}. Nothing to judge in the last 5 minutes."
            : FormattableString.Invariant($"{planned}. Now {count.ShownInTime:0.0}: {(count.InTime >= state.Target.Percent ? "good" : "TOO SLOW")}.");
    }

    private static IReadOnlyList<AnswerCell> Row(string name, LiveCount count) => Row(name, count, foreign: false);

    private static IReadOnlyList<AnswerCell> Row(string name, LiveCount count, bool foreign) =>
        [new(LogText.Show(name), foreign), Wording.Cell(count.Requests), Wording.Cell(count.Refused), Wording.Cell(count.Failed), new(count.Judged == 0 ? "-" : Time(count.Average)), new(count.Judged == 0 ? "-" : Time(count.Slowest))];

    private static IReadOnlyList<AnswerCell> Gauge(LiveGauge gauge)
    {
        string unit = gauge.Unit.Length > 0 ? " " + LogText.Show(gauge.Unit) : "";
        int filled = gauge.Most <= 0 ? 0 : (int)Math.Clamp(BarLength * (double)gauge.Now / gauge.Most, gauge.Now > 0 ? 1 : 0, BarLength);
        return [new(LogText.Show(gauge.Name)), new($"{gauge.Now}{unit}"), new(gauge.Most > 0 ? $"{gauge.Most}{unit}" : ""), new(gauge.Most > 0 ? new string('#', filled) + new string('.', BarLength - filled) : "")];
    }

    private static string Time(double milliseconds) => milliseconds.ToString(milliseconds < 10 ? "0.0" : "0", CultureInfo.InvariantCulture) + " ms";
}
