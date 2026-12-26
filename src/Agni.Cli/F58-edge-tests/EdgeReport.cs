using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Web;

namespace Agni.Cli;

internal sealed record EdgeFailure(EdgeProbe Probe, EdgeResult Result, string Paste);

internal sealed record EdgeReport(
    IReadOnlyList<string> Routes,
    IReadOnlyDictionary<string, int> Tried,
    IReadOnlyList<EdgeFailure> Failures,
    IReadOnlyList<EdgeSkip> Skips,
    int Passed,
    TimeSpan Limit,
    TimeSpan Duration,
    bool RanOut)
{
    private const int MostShownPerReason = 3;

    private const string NotKnown = "Not known: no request got an answer from the function of these routes, so these requests say nothing about what they do:";

    private const int LongestBody = 1_000;

    private const string Indent = "      ";

    private const string NotCounted = "These requests are not counted as tests, and they prove nothing: agni verify and the contract sheet do not know them.";

    public IReadOnlyList<EdgeSkip> Open { get; init; } = [];

    public IReadOnlyList<string> Functions { get; init; } = [];

    public IReadOnlyList<string> NotReached { get; init; } = [];

    public int Total => Passed + Failures.Count;

    public bool Fails => Failures.Count > 0 || RanOut;

    public string Status => Failures.Count > 0 ? "failed" : RanOut ? "timed-out" : Passed == 0 || Functions.Count > 0 && NotReached.Count == Functions.Count ? "nothing-tried" : NotReached.Count > 0 ? "partly" : "passed";

    public string Text()
    {
        var text = new StringBuilder("Requests made from the types and the route lines:\n");
        foreach (string route in Routes)
        {
            int failed = Failures.Count(failure => failure.Probe.Route == route);
            int skipped = Skips.Count(skip => skip.Route == route);
            text.Append(CultureInfo.InvariantCulture, $"{(failed > 0 ? "FAILED  " : Tried.GetValueOrDefault(route) == 0 ? "SKIPPED " : NotReached.Contains(route, StringComparer.Ordinal) ? "PARTLY  " : "TRIED   ")}  {route}  ({Count(Tried.GetValueOrDefault(route), "request")}");
            text.Append(failed > 0 ? string.Create(CultureInfo.InvariantCulture, $", {failed} failed") : string.Empty);
            text.Append(skipped > 0 ? string.Create(CultureInfo.InvariantCulture, $", {skipped} skipped") : string.Empty).Append(")\n");
        }

        foreach (EdgeFailure failure in Failures)
        {
            text.Append("\nFAILED    ").Append(failure.Probe.Route).Append(": ").Append(failure.Probe.Name).Append('\n');
            Line(text, "asked by", AskerText(failure.Probe.Case.Asker));
            Line(text, "request", RequestText(failure));
            Line(text, "row", failure.Result.Row);
            Line(text, "wanted", WantedText(failure.Probe.Case));
            Line(text, "got", string.Create(CultureInfo.InvariantCulture, $"status {failure.Result.Status} {failure.Result.Got}").TrimEnd());
            Line(text, "wrong", failure.Result.Reason);
            Line(text, "note", failure.Probe.Note);
            if (failure.Paste.Length > 0)
            {
                text.Append(Indent).Append("the same request as a test for the program:\n");
                foreach (string line in failure.Paste.TrimEnd('\n').Split('\n'))
                {
                    text.Append(Indent).Append("    ").Append(line).Append('\n');
                }
            }
        }

        if (Open.Count > 0)
        {
            text.Append("\nOpen to other people, because a person approved the shared line of the table. Is that meant?\n");
            foreach (EdgeSkip open in Open)
            {
                text.Append(Indent).Append(open.Route).Append(": ").Append(open.Reason).Append('\n');
            }
        }

        if (NotReached.Count > 0)
        {
            text.Append('\n').Append(NotKnown).Append('\n');
            foreach (string route in NotReached)
            {
                text.Append(Indent).Append(route).Append('\n');
            }
        }

        if (Skips.Count > 0)
        {
            text.Append("\nSkipped, so not checked:\n");
            foreach (IGrouping<string, EdgeSkip> group in Skips.GroupBy(static skip => skip.Reason, StringComparer.Ordinal))
            {
                EdgeSkip[] all = [.. group];
                string cases = string.Join("; ", all.Take(MostShownPerReason).Select(static skip => skip.Route.Length == 0 ? skip.Name : skip.Route + ": " + skip.Name));
                text.Append(CultureInfo.InvariantCulture, $"{Indent}{all.Length} x {group.Key}\n{Indent}    {cases}{(all.Length > MostShownPerReason ? $"; and {all.Length - MostShownPerReason} more" : string.Empty)}\n");
            }
        }

        text.Append(CultureInfo.InvariantCulture, $"\nRequests: {Total} tried, {Failures.Count} failed, {Skips.Count} skipped in {Duration.TotalSeconds:0.0} s (at most {EdgePlans.MostPerRoute} for one route and {EdgePlans.MostInAll} in all, within {TestCommand.Describe(Limit)}).\n");
        return text.Append(NotCounted).Append('\n').ToString();
    }

    public void Write(Utf8JsonWriter w)
    {
        w.WriteStartObject("webRequests");
        w.WriteString("status", Status);
        w.WriteBoolean("countsAsTests", false);
        w.WriteNumber("tried", Total);
        w.WriteNumber("failed", Failures.Count);
        w.WriteNumber("skipped", Skips.Count);
        w.WriteNumber("mostPerRoute", EdgePlans.MostPerRoute);
        w.WriteNumber("mostInAll", EdgePlans.MostInAll);
        w.WriteNumber("timeLimitSeconds", (long)Limit.TotalSeconds);
        w.WriteNumber("durationMs", (long)Duration.TotalMilliseconds);
        w.WriteStartArray("routes");
        foreach (string route in Routes)
        {
            w.WriteStartObject();
            w.WriteString("route", route);
            w.WriteNumber("tried", Tried.GetValueOrDefault(route));
            w.WriteNumber("failed", Failures.Count(failure => failure.Probe.Route == route));
            w.WriteNumber("skipped", Skips.Count(skip => skip.Route == route));
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("failures");
        foreach (EdgeFailure failure in Failures)
        {
            w.WriteStartObject();
            w.WriteString("route", failure.Probe.Route);
            w.WriteString("case", failure.Probe.Name);
            w.WriteString("askedBy", AskerText(failure.Probe.Case.Asker));
            w.WriteString("request", RequestText(failure));
            w.WriteString("row", failure.Result.Row);
            w.WriteString("wanted", WantedText(failure.Probe.Case));
            w.WriteNumber("status", failure.Result.Status);
            w.WriteString("got", failure.Result.Got);
            w.WriteString("message", failure.Result.Reason);
            w.WriteString("note", failure.Probe.Note);
            w.WriteString("test", failure.Paste);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("notReached");
        foreach (string route in NotReached)
        {
            w.WriteStringValue(route);
        }

        w.WriteEndArray();
        w.WriteStartArray("open");
        foreach (EdgeSkip open in Open)
        {
            w.WriteStartObject();
            w.WriteString("route", open.Route);
            w.WriteString("case", open.Name);
            w.WriteString("reason", open.Reason);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteStartArray("skips");
        foreach (EdgeSkip skip in Skips)
        {
            w.WriteStartObject();
            w.WriteString("route", skip.Route);
            w.WriteString("case", skip.Name);
            w.WriteString("reason", skip.Reason);
            w.WriteEndObject();
        }

        w.WriteEndArray();
        w.WriteEndObject();
    }

    private static void Line(StringBuilder text, string name, string value)
    {
        if (value.Length > 0)
        {
            text.Append(Indent).Append(name).Append(": ").Append(value).Append('\n');
        }
    }

    private static string AskerText(EdgeAsker asker) =>
        !asker.SignedIn ? "nobody signed in"
            : "a signed-in person" + (asker.Roles.Count == 0 ? " without a role" : " with the role " + string.Join(", ", asker.Roles)) + (asker.Fresh ? ", with a fresh proof" : string.Empty);

    private static string RequestText(EdgeFailure failure)
    {
        EdgeRequest request = failure.Probe.Case.Request;
        var text = new StringBuilder(request.Method + " " + (failure.Result.Address.Length > 0 ? failure.Result.Address : request.Address));
        foreach ((string name, string value) in request.Headers)
        {
            text.Append(", ").Append(name).Append(": ").Append(value);
        }

        if (request.DeclaredLength is { } length)
        {
            return text.Append(CultureInfo.InvariantCulture, $", Content-Length: {length}").ToString();
        }

        if (request.Body.Length > 0)
        {
            text.Append(", ").Append(request.ContentType).Append(": ")
                .Append(request.Body.Length <= LongestBody ? request.Body : request.Body[..LongestBody] + string.Create(CultureInfo.InvariantCulture, $" ... ({request.Body.Length} characters)"));
        }

        return text.ToString();
    }

    private static string WantedText(EdgeCase made) => made switch
    {
        { Rows: not null } => "nothing of the row of the other person, and no change to it",
        { Wanted.Status: 0 } => "no unexpected failure, no secret, and refusals in the usual form",
        _ => string.Create(CultureInfo.InvariantCulture, $"status {made.Wanted.Status}") + (made.Wanted.Kind.Length > 0 ? " " + made.Wanted.Kind : string.Empty)
            + (made.Wanted.Place.Length > 0 ? " that names the place " + made.Wanted.Place : string.Empty),
    };

    private static string Count(int count, string word) => string.Create(CultureInfo.InvariantCulture, $"{count} {word}{(count == 1 ? string.Empty : "s")}");
}
