using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Lock;
using Agni.Tests.Functions;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Interfaces;

internal static class InterfaceSheetTests
{
    private const string Intro = "interface Shape {\n    fn area() -> Int\n";
    private const string Low = "        ensures result >= 0\n";
    private const string High = "        ensures result <= 10\n";
    private const string End = "}\n";
    private const string Approved = Intro + Low + High + End;
    private const string SourceName = "shape.agni";
    private const string BaselineName = "shape.baseline.json";
    private const string Program = Intro + Low + """
        }
        record Square: Shape {
            side: Int
            fn area() -> Int
                ensures result == 4
            {
                return side * side
            }
        }
        fn main() {
            let square = Square(side: 2)
            print("{square.area()}")
        }
        """;

    [Test]
    private static Task Interface_sheet_lock_and_intent(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("text sheet and runtime parity", TextAndRunAsync),
                ("JSON uses declaration order and keeps added promises on the implementation", JsonAsync),
                ("check counts promises that come only from an interface", async token =>
                {
                    using CliKit kit = CliKit.Open("f27-interface-count");
                    await kit.WriteAsync(SourceName, Intro + Low + "}\nrecord Square: Shape {\n    side: Int\n    fn area() -> Int {\n        return 4\n    }\n}\n"
                        + "fn main() {\n    print(\"{Square(side: 2).area()}\")\n}\n", token).ConfigureAwait(false);
                    ProcessResult check = await kit.AgniAsync(token, "check", SourceName).ConfigureAwait(false);
                    Check.Equal(0, check.ExitCode, check.Error);
                    Check.Contains("Promises: 1 of 1 promise proved", check.Output);
                }),
                LockRow("changed", Approved, Intro + Low.Replace("0", "1", StringComparison.Ordinal) + High + End,
                    "3:9", "AGNI3040", "changed interface promise"),
                LockRow("added to a file with an older baseline", Intro + End, Intro + Low + End,
                    "3:9", "AGNI3041", "added interface promise", oldFormat: true),
                ("removed record conformance", RemovedConformanceAsync),
                LockRow("removed", Approved, Intro + Low + End, "2:8", "AGNI3042", "removed interface promise"),
            ], cancellationToken);

    private static async Task RemovedConformanceAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f27-provider-lock");
        await kit.WriteAsync(SourceName, Program, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(BaselineName, await SheetJsonAsync(kit, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult legacy = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
        Check.Equal(0, legacy.ExitCode, legacy.Error);
        ProcessResult approval = await kit.AgniAsync(cancellationToken, "contracts", SourceName, "--approve").ConfigureAwait(false);
        Check.Equal(0, approval.ExitCode, approval.Error);

        await kit.WriteAsync(SourceName, Program.Replace("Square: Shape", "Square", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult denied = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
        Check.Equal(1, denied.ExitCode, denied.Error);
        Check.Contains("AGNI3042", denied.Error);
        Check.Contains("of Square.area was removed", denied.Error);
        ProcessResult reviewed = await kit.AgniAsync(cancellationToken, "contracts", SourceName, "--approve").ConfigureAwait(false);
        Check.Equal(0, reviewed.ExitCode, reviewed.Error);
        Check.Contains("removed promise of Square.area", reviewed.Output);
    }

    private static async Task TextAndRunAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f27-interface-text");
        await kit.WriteAsync(SourceName, Program, cancellationToken).ConfigureAwait(false);
        ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", SourceName).ConfigureAwait(false);
        Check.Equal(0, sheet.ExitCode, sheet.Error);
        Check.Contains(": 2 functions, 1 interface,", sheet.Output);
        Check.Contains("Interfaces:\n   interface Shape\n      fn area() -> Int\n          ensures result >= 0\n            Reading. the result is at least 0", sheet.Output);
        Check.Contains("   keeps the promise of Shape.area\n       ensures result == 4\n", sheet.Output);
        Check.Contains("\n       ensures result >= 0 (from Shape)\n   Reading. ", sheet.Output);

        CoreKit.Run interpreted = await CoreKit.RunAsync(Program, cancellationToken).ConfigureAwait(false);
        CoreKit.Finished(interpreted);
        ProcessResult compiled = await kit.AgniAsync(cancellationToken, "run", SourceName).ConfigureAwait(false);
        Check.Equal(0, compiled.ExitCode, compiled.Error);
        Check.Equal("4\n", interpreted.Output);
        Check.Equal(interpreted.Output, compiled.Output);
    }

    private static async Task JsonAsync(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f27-interface-json");
        string source = "type Percent = Int where value >= 0 and value <= 100\n"
            + "interface Zed { fn measure(rate: Percent) }\n" + Program.Replace(Intro + Low + End,
            Intro + Low + High + "    fn draw()\n" + End, StringComparison.Ordinal)
            .Replace("    side: Int\n", "    side: Int\n    fn draw() {}\n", StringComparison.Ordinal);
        await kit.WriteAsync(SourceName, source, cancellationToken).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(await SheetJsonAsync(kit, cancellationToken).ConfigureAwait(false));
        JsonElement root = document.RootElement;
        JsonElement interfaces = root.GetProperty("interfaces");
        Check.Equal("Zed,Shape", Names(interfaces));
        JsonElement fact = root.GetProperty("typeFacts")[0];
        Check.Equal("Percent", fact.GetProperty("name").GetString());
        Check.Equal("Zed.measure: parameter rate", fact.GetProperty("uses")[0].GetString());
        JsonElement members = interfaces[1].GetProperty("members");
        Check.Equal("Shape.area,Shape.draw", Names(members));
        Check.Equal("fn area() -> Int", members[0].GetProperty("header").GetString());
        JsonElement lines = members[0].GetProperty("promises");
        Check.Equal("ensures result >= 0,ensures result <= 10", string.Join(',', lines.EnumerateArray().Select(p => p.GetProperty("text").GetString())));
        Check.Equal("the result is at least 0", lines[0].GetProperty("reading").GetString());
        Check.Equal("Guarded", lines[0].GetProperty("verdict").GetString());
        JsonElement implementation = root.GetProperty("functions").EnumerateArray().Single(f => f.GetProperty("name").GetString() == "Square.area");
        Check.Equal("Shape.area", implementation.GetProperty("keepsPromisesOf")[0].GetString());
        Check.Contains("keeps the promise of Shape.area", implementation.GetProperty("reading").GetString()!);
        JsonElement added = implementation.GetProperty("promises");
        Check.Equal(1, added.GetArrayLength());
        Check.Equal("ensures result == 4", added[0].GetProperty("text").GetString());
        Check.Equal("ensures result >= 0 (from Shape): Proved, ensures result <= 10 (from Shape): Guarded", string.Join(", ", implementation.GetProperty("inheritedPromises").EnumerateArray()
            .Select(static p => p.GetProperty("text").GetString() + ": " + p.GetProperty("verdict").GetString())));
    }

    private static string Names(JsonElement entries) =>
        string.Join(',', entries.EnumerateArray().Select(entry => entry.GetProperty("name").GetString()));

    private static (string, Func<CancellationToken, Task>) LockRow(
        string label, string before, string after, string location, string code, string change, bool oldFormat = false) =>
        (label, async cancellationToken =>
        {
            using CliKit kit = CliKit.Open("f27-interface-lock");
            await kit.WriteAsync(SourceName, before, cancellationToken).ConfigureAwait(false);
            string saved = await SheetJsonAsync(kit, cancellationToken).ConfigureAwait(false);
            if (oldFormat)
            {
                JsonObject old = JsonNode.Parse(saved)!.AsObject();
                old.Remove("interfaces");
                saved = old.ToJsonString();
            }

            (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(saved);
            Check.True(baseline is not null, string.Join(", ", problems));
            await kit.WriteAsync(BaselineName, saved, cancellationToken).ConfigureAwait(false);
            ProcessResult current = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
            Check.Equal(0, current.ExitCode, current.Error);

            await kit.WriteAsync(SourceName, after, cancellationToken).ConfigureAwait(false);
            ProcessResult denied = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
            Check.Equal(1, denied.ExitCode, denied.Error);
            Check.Contains($"{SourceName}:{location}: error {code}:", denied.Error);
            Check.Contains("interface promise", denied.Error);
            Check.Contains($"{SourceName}: 1 error.", denied.Error);

            string updated = await SheetJsonAsync(kit, cancellationToken).ConfigureAwait(false);
            var checkedFile = CoreKit.Checked(after, SourceName);
            IReadOnlyList<string> changes = BaselineChanges.Describe(Agni.SpecQuality.SheetBuilder.Build(checkedFile.Tree, checkedFile: checkedFile), baseline);
            Check.Equal(1, changes.Count, string.Join("\n", changes));
            Check.Contains(change, changes[0]);
            await kit.WriteAsync(BaselineName, updated, cancellationToken).ConfigureAwait(false);
            ProcessResult rechecked = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
            Check.Equal(0, rechecked.ExitCode, rechecked.Error);
        });

    [Test]
    private static async Task Reordered_interface_promises_require_approval(CancellationToken cancellationToken)
    {
        var (_, guarantees) = LockRow("guarantees", Approved, Intro + High + Low + End,
            "4:9", "AGNI3040", "'ensures result >= 0' now comes after 'ensures result <= 10'");
        await guarantees(cancellationToken).ConfigureAwait(false);

        const string header = "interface Shape {\n    fn area(size: Int) -> Int\n";
        const string min = "        requires size >= 0\n";
        const string max = "        requires size <= 10\n";
        var (_, requirements) = LockRow("requirements", header + min + max + Low + End, header + max + min + Low + End,
            "4:9", "AGNI3040", "'requires size >= 0' now comes after 'requires size <= 10'");
        await requirements(cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Public_interface_member_intent_appears_on_the_sheet(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f27-interface-intent");
        string note = new string('/', 2) + " Gives the area.";
        string annotated = "pub interface Shape {\n    " + note + "\n    fn area() -> Int\n" + Low + End;
        await kit.WriteAsync(SourceName, annotated + "interface Private { fn draw() }\n", cancellationToken).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(await SheetJsonAsync(kit, cancellationToken).ConfigureAwait(false));
        Check.Equal(note, document.RootElement.GetProperty("interfaces")[0].GetProperty("members")[0].GetProperty("intent")[0].GetString());
    }

    [Test]
    private static async Task Public_interface_members_require_adjacent_intent(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f27-interface-missing-intent");
        string comment = new('/', 2);
        foreach ((string prior, string reason, int line) in new (string, string, int)[]
        {
            ("", "there is no comment directly above it", 2),
            ("    " + comment + "   \n", "the comment directly above it is empty", 3),
            ("    " + comment + " Gives the area.\n\n", "a blank line separates it from the comment above", 4),
        })
        {
            await kit.WriteAsync(SourceName, "pub interface Shape {\n" + prior + "    fn area() -> Int\n" + End, cancellationToken).ConfigureAwait(false);
            ProcessResult denied = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
            Check.Equal(1, denied.ExitCode, denied.Error);
            Check.Contains($"{SourceName}:{line}:8: error AGNI3080: The public interface member Shape.area has no intent line: {reason}", denied.Error);
            Check.Contains($"{SourceName}: 1 error.", denied.Error);
        }

        await kit.WriteAsync(SourceName, comment + " Describes the interface.\npub interface Shape { fn area() -> Int }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult inline = await kit.AgniAsync(cancellationToken, "check", SourceName).ConfigureAwait(false);
        Check.Equal(1, inline.ExitCode, inline.Error);
        Check.Contains("shape.agni:2:26: error AGNI3080: The public interface member Shape.area has no intent line", inline.Error);
    }

    private static async Task<string> SheetJsonAsync(CliKit kit, CancellationToken cancellationToken)
    {
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", SourceName, "--json").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, result.Error + result.Output);
        return result.Output;
    }
}
