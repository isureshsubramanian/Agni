using System.Text;
using System.Text.Json;
using Agni.Cli;
using Agni.SpecQuality;
using Agni.TestRunner;

namespace Agni.Tests.WeakSpots;

internal static class WeakSpotJsonTests
{
    private static JsonDocument Written(SpecFinding finding)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            SpecReport.WriteFinding(writer, finding);
        }

        return JsonDocument.Parse(Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Test]
    private static Task Json_for_weak_spot_findings(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("a wrong version lists the input where it differs", static async _ =>
                {
                    await Task.Yield();
                    var finding = new SpecFinding("step-wrong-version-1a2b", "step", "wrong-version", "step: a wrong version keeps the promise.", "ensures result == x + 1", [("x", "0"), ("result", "0")]);
                    using JsonDocument doc = Written(finding);
                    JsonElement root = doc.RootElement;
                    Check.SameItems(["id", "function", "kind", "message", "suggestion", "inputs"], root.EnumerateObject().Select(static p => p.Name), "fields");
                    Check.Equal("wrong-version", root.GetProperty("kind").GetString(), "kind");
                    Check.Equal("ensures result == x + 1", root.GetProperty("suggestion").GetString(), "suggestion");
                    JsonElement[] inputs = [.. root.GetProperty("inputs").EnumerateArray()];
                    Check.SameItems(["x = 0", "result = 0"], inputs.Select(static i => i.GetProperty("name").GetString() + " = " + i.GetProperty("value").GetString()), "inputs");
                }),
                ("a gap with no suggestion writes null and an empty input list", static async _ =>
                {
                    await Task.Yield();
                    var finding = new SpecFinding("total-case-gap-9f00", "total", "case-gap", "total: nothing is promised when values.length == 0.", null, []);
                    using JsonDocument doc = Written(finding);
                    Check.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("suggestion").ValueKind, "suggestion");
                    Check.Equal(0, doc.RootElement.GetProperty("inputs").GetArrayLength(), "inputs");
                    Check.Equal("case-gap", doc.RootElement.GetProperty("kind").GetString(), "kind");
                }),
            ],
            cancellationToken);
}
