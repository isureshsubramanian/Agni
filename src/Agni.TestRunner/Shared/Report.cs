using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.TestRunner;

public static class Report
{
    public static string Line(TestResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        string word = result.Outcome switch
        {
            TestOutcome.Passed => "PASS",
            TestOutcome.Failed => "FAIL",
            TestOutcome.Skipped => "SKIP",
            _ => "STOP",
        };
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"{word}  {result.Group}  {result.Name}  ({result.Duration.TotalMilliseconds:0} ms)");
        if (result.Message is not null && result.Outcome != TestOutcome.Passed)
        {
            foreach (string line in result.Message.ReplaceLineEndings("\n").Split('\n'))
            {
                text.AppendLine().Append("      ").Append(line);
            }
        }

        return text.ToString();
    }

    public static string Summary(IReadOnlyList<TestResult> results, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(results);
        (int passed, int failed, int cancelled) = Count(results);
        int skipped = results.Count(static r => r.Outcome == TestOutcome.Skipped);
        string skippedText = skipped > 0 ? string.Create(CultureInfo.InvariantCulture, $"{skipped} skipped, ") : string.Empty;
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Result: {passed} passed, {failed} failed, {cancelled} cancelled, {skippedText}{results.Count} total in {duration.TotalSeconds:0.0} s");
    }

    public static string Json(IReadOnlyList<TestResult> results, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(results);
        (int passed, int failed, int cancelled) = Count(results);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteNumber("passed", passed);
            writer.WriteNumber("failed", failed);
            writer.WriteNumber("cancelled", cancelled);
            writer.WriteNumber("skipped", results.Count(static r => r.Outcome == TestOutcome.Skipped));
            writer.WriteNumber("total", results.Count);
            writer.WriteNumber("durationMs", (long)duration.TotalMilliseconds);
            writer.WriteStartArray("tests");
            foreach (TestResult result in results)
            {
                writer.WriteStartObject();
                writer.WriteString("group", result.Group);
                writer.WriteString("name", result.Name);
                writer.WriteString("outcome", result.Outcome switch
                {
                    TestOutcome.Passed => "passed",
                    TestOutcome.Failed => "failed",
                    TestOutcome.Skipped => "skipped",
                    _ => "cancelled",
                });
                writer.WriteNumber("durationMs", (long)result.Duration.TotalMilliseconds);
                if (result.Message is not null)
                {
                    writer.WriteString("message", result.Message);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static (int Passed, int Failed, int Cancelled) Count(IReadOnlyList<TestResult> results) =>
        (results.Count(static r => r.Outcome == TestOutcome.Passed),
         results.Count(static r => r.Outcome == TestOutcome.Failed),
         results.Count(static r => r.Outcome == TestOutcome.Cancelled));
}
