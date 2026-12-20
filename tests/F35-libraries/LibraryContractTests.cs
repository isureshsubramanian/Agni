using System.Text;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryContractTests
{
    private static readonly string Note = new('/', 2);

    internal static readonly string Library =
        "pub type Quantity = Int where value >= 1 and value <= 1000\n\n"
        + Note + " Keeps a number inside the range from low to high.\n"
        + "pub fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n    ensures result >= low and result <= high\n{\n"
        + "    if n < low {\n        return low\n    }\n    if n > high {\n        return high\n    }\n    return n\n}\n\n"
        + "fn helper(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\n"
        + Note + " Takes a quantity.\n"
        + "pub fn take(q: Quantity) -> Int {\n    return helper(q)\n}\n\n"
        + "pub record Order {\n    item: Text\n    count: Quantity\n\n    " + Note + " Gives the count.\n    pub fn size() -> Int\n        ensures result >= 1\n    {\n        return count\n    }\n}\n\n"
        + "record Hidden {\n    secret: Int\n}\n\n"
        + "pub choice Size {\n    Small\n    Large(extra: Int)\n}\n\n"
        + "pub interface Shape {\n    " + Note + " Gives the area.\n    fn area() -> Float\n        ensures result >= 0.0\n}\n\n"
        + "interface Inside {\n    fn tick() -> Int\n}\n\n"
        + "pub keeper Stock {\n    var on_hand: Int\n\n    invariant on_hand >= 0\n\n    fn count() -> Int {\n        return on_hand\n    }\n}\n";

    [Test]
    private static async Task Library_contract_round_trips_and_refuses_malformed_or_newer_contracts_with_their_problems(CancellationToken cancellationToken)
    {
        (string Label, Action CheckCase)[] rows =
        [
            ("round trip keeps every pub part and its verdicts", Round_trip),
            ("same input gives identical bytes", Same_input_same_bytes),
            ("malformed contracts are refused with their problems", Malformed_is_refused),
            ("newer or unknown format versions are refused", Newer_format_is_refused),
        ];
        foreach ((string label, Action checkCase) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                checkCase();
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException(label + ": " + failure.Message, failure);
            }
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static LibraryContract Contract()
    {
        SyntaxTree tree = Parser.Parse(new SourceFile("shop.agni", Library));
        CheckedFile file = Checker.Check(tree);
        Check.True(!file.HasErrors, "the library checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        ContractSheet sheet = SheetBuilder.Build(tree, _ => Verdict.Proved, null, file);
        return LibraryContracts.Build("shop", tree, sheet);
    }

    private static void Round_trip()
    {
        LibraryContract built = Contract();
        LibraryContract withBound = built with
        {
            Functions = [.. built.Functions, new LibraryFunction("halve", "pub fn halve(n: Int) -> Int", [], [new LibraryPromise("ensures", "ensures result * 2 <= n", Verdict.Bounded) { Bound = 8 }], Verdict.Bounded)],
        };
        byte[] first = LibraryContracts.Write(withBound);
        string json = Encoding.UTF8.GetString(first);
        Check.Contains("\"formatVersion\": 1", json);
        Check.SameItems(["clamp", "take", "Order.size", "halve"], withBound.Functions.Select(static f => f.Name), "pub functions only");
        Check.SameItems(["range Quantity", "record Order", "choice Size"], built.Types.Select(static t => t.Kind + " " + t.Name), "pub ranges, records and choices only");
        Check.SameItems(["Shape"], built.Interfaces.Select(static i => i.Name), "pub interfaces only");
        Check.DoesNotContain("helper", json);
        Check.DoesNotContain("Hidden", json);
        Check.DoesNotContain("Inside", json);
        LibraryFunction clamp = built.Functions[0];
        Check.Equal("pub fn clamp(n: Int, low: Int, high: Int) -> Int", clamp.Header);
        Check.SameItems([Note + " Keeps a number inside the range from low to high."], clamp.Intent, "intent line");
        Check.SameItems(["requires low <= high Proved", "ensures result >= low and result <= high Proved"],
            clamp.Promises.Select(static p => p.Text + " " + Verdicts.Name(p.Verdict)), "promises and verdicts");
        Check.SameItems(["item: Text", "count: Quantity"], built.Types[1].Members, "record fields");
        Check.SameItems(["pub type Quantity = Int where value >= 1 and value <= 1000", "pub record Order", "pub choice Size"], built.Types.Select(static t => t.Header), "type headers");
        Check.SameItems(["Small", "Large(extra: Int)"], built.Types[2].Members, "choice cases");
        Check.True(built.TypeRules.Any(static r => r.Name == "Quantity"), "the Quantity rule is listed:\n" + json);
        Check.SameItems(["invariant on_hand >= 0"], built.KeeperRules.Select(static r => r.Text), "keeper rules");
        Check.SameItems(["ensures result >= 0.0"], built.Interfaces[0].Members.SelectMany(static m => m.Promises).Select(static p => p.Text), "interface promises");
        LibraryContractRead read = LibraryContracts.Read(first);
        Check.True(read.IsValid, "the written contract reads back: " + string.Join("; ", read.Problems));
        Check.Equal(json, Encoding.UTF8.GetString(LibraryContracts.Write(read.Contract!)), "written again");
        Check.Equal(8, read.Contract!.Functions[^1].Promises[0].Bound, "bound kept");
    }

    private static void Same_input_same_bytes()
    {
        byte[] first = LibraryContracts.Write(Contract());
        byte[] second = LibraryContracts.Write(Contract());
        Check.True(first.AsSpan().SequenceEqual(second), "two builds from the same input write the same bytes");
    }

    private static void Malformed_is_refused()
    {
        (string Json, string[] Problems)[] cases =
        [
            ("{ not json", ["The library contract is not valid JSON"]),
            ("[1, 2]", ["The library contract must be a JSON object; found a list."]),
            ("{\"formatVersion\": 1}", ["the library contract: missing field \"library\".", "the library contract: missing field \"functions\".", "the library contract: missing field \"keeperRules\"."]),
            ("{\"formatVersion\": 1, \"library\": 3, \"functions\": {}, \"types\": [], \"interfaces\": [], \"typeRules\": [], \"keeperRules\": [], \"extra\": true}",
                ["library must be a text; found a number.", "functions must be a list; found an object.", "unknown field \"extra\"."]),
            ("{\"formatVersion\": 1, \"library\": \"x\", \"functions\": [{\"name\": \"f\", \"header\": \"fn f()\", \"intent\": [], \"verdict\": \"Sure\", \"promises\": [{\"kind\": \"maybe\", \"text\": \"t\", \"verdict\": \"Proved\", \"bound\": 3}]}], \"types\": [7], \"interfaces\": [], \"typeRules\": [], \"keeperRules\": []}",
                ["functions[0]: verdict must be Proved, Bounded, Tested or Guarded; found \"Sure\".", "functions[0].promises[0]: kind must be \"requires\" or \"ensures\"; found \"maybe\".",
                    "functions[0].promises[0]: bound is only allowed with the verdict Bounded.", "types[0] must be an object; found a number."]),
            ("{\"formatVersion\": 1, \"formatVersion\": 1}", ["The library contract is not valid JSON"]),
        ];
        foreach ((string json, string[] problems) in cases)
        {
            LibraryContractRead read = LibraryContracts.Read(json);
            Check.True(read.Contract is null, "refused: " + json);
            string all = string.Join("\n", read.Problems);
            foreach (string problem in problems)
            {
                Check.Contains(problem, all);
            }
        }

        LibraryContractRead bytes = LibraryContracts.Read(new byte[] { 0x7B, 0xFF, 0xFE, 0x7D });
        Check.True(bytes.Contract is null && bytes.Problems.Count == 1, "bad bytes are refused without throwing");
        Check.True(LibraryContracts.Read((string?)null).Contract is null, "nothing is refused");
    }

    private static void Newer_format_is_refused()
    {
        string written = Encoding.UTF8.GetString(LibraryContracts.Write(Contract()));
        (string Version, string Problem)[] cases =
        [
            ("2", "The library contract uses format version 2, which is newer than this Agni reads (version 1). Update Agni to use this library."),
            ("0", "The library contract uses format version 0, which is not a known format version (this Agni reads version 1)."),
            ("\"1\"", "formatVersion must be a whole number; found a text."),
        ];
        foreach ((string version, string problem) in cases)
        {
            LibraryContractRead read = LibraryContracts.Read(written.Replace("\"formatVersion\": 1", "\"formatVersion\": " + version, StringComparison.Ordinal));
            Check.True(read.Contract is null, "refused: version " + version);
            Check.SameItems([problem], read.Problems, "problems for version " + version);
        }

        LibraryContractRead missing = LibraryContracts.Read("{\"library\": \"x\"}");
        Check.SameItems(["The library contract has no formatVersion field."], missing.Problems, "missing version");
    }
}
