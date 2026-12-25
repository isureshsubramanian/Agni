using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Tooling;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.JsonGroup;

internal static class JsonApprovalTests
{
    private const string Order =
        "pub record Order {\n    id: Int json \"orderId\" as text\n    note: Text?\n}\n\npub choice Pay { Cash json \"cash\", Card(last: Text) json \"card\" }\n";

    private const string Used = "\nfn read(text: Text) -> Result<Order, JsonError> {\n    return from_json(text)\n}\n";

    private const string Plain = "pub record R {\n    a: Int\n}\n";

    private const string Used2 = "\nfn write(r: R) -> Result<Text, JsonError> {\n    return to_json(r)\n}\n";

    [Test]
    private static Task Approved_json_names_are_watched(CancellationToken cancellationToken)
    {
        const string Approved = Order + Used;
        (string Name, string Before, string Now, string[] Expected)[] rows =
        [
            ("unchanged", Approved, Approved, []),
            ("the order of the fields", Approved, Approved.Replace("    id: Int json \"orderId\" as text\n    note: Text?\n", "    note: Text?\n    id: Int json \"orderId\" as text\n", StringComparison.Ordinal), []),
            ("the Agni name only", Approved, Approved.Replace("id: Int", "number: Int", StringComparison.Ordinal), []),
            ("the JSON name", Approved, Approved.Replace("orderId", "id", StringComparison.Ordinal), ["JSON names of Order changed", "\"orderId\" as text is gone; \"id\" as text is new", "@id"]),
            ("no JSON name any more", Approved, Approved.Replace(" json \"orderId\"", string.Empty, StringComparison.Ordinal).Replace(" as text", string.Empty, StringComparison.Ordinal), ["\"orderId\" as text is gone; \"id\" is new"]),
            ("no longer a text", Approved, Approved.Replace(" as text", string.Empty, StringComparison.Ordinal), ["\"orderId\" as text is gone; \"orderId\" is new"]),
            ("a field with its usual name", Approved, Approved.Replace("note:", "remark:", StringComparison.Ordinal), ["\"note\" is gone; \"remark\" is new", "@remark"]),
            ("a new field", Approved, Approved.Replace("    note: Text?\n", "    note: Text?\n    more: Int\n", StringComparison.Ordinal), ["\"more\" is new"]),
            ("a case", Approved, Approved.Replace("\"cash\"", "\"money\"", StringComparison.Ordinal), ["JSON names of Pay changed", "case \"cash\" is gone; case \"money\" is new"]),
            ("a field of a case", Approved, Approved.Replace("last: Text", "last: Text json \"lastFour\"", StringComparison.Ordinal), ["\"last\" in \"card\" is gone; \"lastFour\" in \"card\" is new"]),
            ("a choice that gets its first field", "pub choice Way { Slow, Fast json \"fast\" }\n", "pub choice Way { Slow(days: Int), Fast json \"fast\" }\n", ["\"kind\" is new; \"days\" in \"Slow\" is new"]),
            ("the type is gone", Approved, Order.Replace("pub record Order", "record Order", StringComparison.Ordinal) + Used, ["The approved JSON names of Order (\"orderId\" as text, \"note\") are not watched any more", "is not pub any more"]),
            ("no JSON call uses the type any more", Plain + Used2, Plain, ["The approved JSON names of R (\"a\") are not watched any more", "is not used with JSON in this file any more"]),
            ("the last mark is gone", "pub record R {\n    a: Int json \"b\"\n}\n", Plain, ["\"b\" is gone; \"a\" is new"]),
            ("a record that becomes a plain choice", "pub record F {\n    on: Bool\n    off: Bool\n}\n" + Used2.Replace("R)", "F)", StringComparison.Ordinal), "pub choice F { On json \"on\", Off json \"off\" }\n" + Used2.Replace("R)", "F)", StringComparison.Ordinal), ["\"on\" is gone", "case \"on\" is new"]),
            ("a mark that repeats the Agni name", "pub record R {\n    a: Int json \"a\"\n}\n", "pub record R {\n    b: Int\n}\n", ["\"a\" is gone; \"b\" is new"]),
            ("a record without fields", Approved, Approved + "\npub record Empty {}\n" + Used2.Replace("R)", "Empty)", StringComparison.Ordinal), ["JSON names of Empty (no names) are not approved yet"]),
            ("a new type", Approved, Approved + "\npub record More {\n    a: Int json \"b\"\n}\n", ["JSON names of More (\"b\") are not approved yet"]),
            ("a type that is not pub", "record A {\n    a: Int json \"b\"\n}\n", "record A {\n    a: Int json \"c\"\n}\n", []),
            ("a type without JSON", "pub record A {\n    a: Int\n}\n", "pub record A {\n    b: Int\n}\n", []),
            ("a generic type", "pub record Box<T> {\n    a: T\n}\n\nfn w(b: Box<Int>) -> Result<Text, JsonError> {\n    return to_json([b])\n}\n", "pub record Box<T> {\n    b: T\n}\n\nfn w(b: Box<Int>) -> Result<Text, JsonError> {\n    return to_json([b])\n}\n", ["JSON names of Box changed", "\"a\" is gone; \"b\" is new"]),
        ];
        foreach ((string name, string before, string now, string[] expected) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IReadOnlyList<Diagnostic> found = Compared(BaselineJson(CheckedSheet(before)), now);
            string shown = name + ": " + DiagnosticText.Format(found);
            Check.Equal(expected.Length == 0 ? 0 : 1, found.Count, shown);
            foreach (string part in expected)
            {
                Check.Equal(DiagnosticCodes.JsonNamesNotApproved.Code, found[0].Code, shown);
                Check.Equal(Severity.Warning, found[0].Severity, shown);
                if (part[0] == '@')
                {
                    Check.Equal(part[1..], Underlined(found[0]), shown);
                }
                else
                {
                    Check.Contains(part, found[0].Message);
                }
            }
        }

        const string Bare = "{\"sheetVersion\":1,\"functions\":[],\"foreign\":[],\"assumptionCount\":0";
        Check.Equal(2, Compared(Bare + "}", Approved).Count, "an older approval file approves no JSON names");
        foreach (string broken in new[] { "1", "[1]", "[{\"name\":\"A\"}]", "[{\"name\":\"A\",\"names\":[1]}]", "[{\"name\":\"A\",\"names\":[]},{\"name\":\"A\",\"names\":[]}]" })
        {
            Check.True(Baseline.Read(Bare + ",\"jsonNames\":" + broken + "}").Baseline is null, "a damaged approval file is refused: " + broken);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_changed_json_name_waits_for_a_person_but_still_runs(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("json-approval");
        _ = await kit.WriteAsync("types.agni", Order, cancellationToken).ConfigureAwait(false);
        string main = await kit.WriteAsync("main.agni", "use types\n\nfn main() {\n    print(\"{to_json(types.Order(id: 1, note: None))}\")\n}\n", cancellationToken).ConfigureAwait(false);
        string types = Path.Combine(kit.Folder, "types.agni");
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", main, "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, approved.Output + approved.Error);
        Check.Contains("added JSON names of types.Order: \"orderId\" as text, \"note\"", approved.Output);
        Check.Contains("types.Order: \"orderId\" as text, \"note\"", (await kit.AgniAsync(cancellationToken, "contracts", main).ConfigureAwait(false)).Output);
        Check.DoesNotContain("AGNI3049", (await kit.AgniAsync(cancellationToken, "check", main).ConfigureAwait(false)).Error);

        await File.WriteAllTextAsync(types, Order.Replace("orderId", "id", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        ProcessResult check = await kit.AgniAsync(cancellationToken, "check", main).ConfigureAwait(false);
        Check.Equal(0, check.ExitCode, check.Output + check.Error);
        Check.Contains("AGNI3049", check.Error);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", main).ConfigureAwait(false);
        Check.Contains("\\\"id\\\":\\\"1\\\"", run.Output);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", main).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, audit.Output + audit.Error);
        Check.Contains("JSON names of types.Order changed", audit.Output);

        string item = await kit.WriteAsync("item.agni", "use types\n\npub record Item {\n    id: Int json \"itemId\"\n}\n", cancellationToken).ConfigureAwait(false);
        _ = await kit.AgniAsync(cancellationToken, "contracts", item, "--approve").ConfigureAwait(false);
        await File.WriteAllTextAsync(item, "pub record Item {\n    id: Int json \"other\"\n}\n", cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(main, "use item\n" + await File.ReadAllTextAsync(main, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        Check.Contains("item.agni: The JSON names of Item changed", (await kit.AgniAsync(cancellationToken, "audit", main).ConfigureAwait(false)).Output);
        _ = await kit.AgniAsync(cancellationToken, "contracts", item, "--approve").ConfigureAwait(false);

        ProcessResult again = await kit.AgniAsync(cancellationToken, "contracts", main, "--approve").ConfigureAwait(false);
        Check.Contains("changed JSON names of types.Order: \"orderId\" as text is gone; \"id\" as text is new", again.Output);
        Check.DoesNotContain("AGNI3049", (await kit.AgniAsync(cancellationToken, "check", main).ConfigureAwait(false)).Error);
        Check.Equal(0, (await kit.AgniAsync(cancellationToken, "audit", main).ConfigureAwait(false)).ExitCode, "nothing waits after the approval");
        await File.WriteAllTextAsync(main, "fn main() {}\n", cancellationToken).ConfigureAwait(false);
        Check.Contains("removed JSON names of types.Order: \"id\" as text, \"note\"", (await kit.AgniAsync(cancellationToken, "contracts", main, "--approve").ConfigureAwait(false)).Output);

        string own = await kit.WriteAsync("own.agni", Plain + Used2, cancellationToken).ConfigureAwait(false);
        _ = await kit.AgniAsync(cancellationToken, "contracts", own, "--approve").ConfigureAwait(false);
        await File.WriteAllTextAsync(own, Plain, cancellationToken).ConfigureAwait(false);
        Check.Contains("removed JSON names of R: \"a\"", (await kit.AgniAsync(cancellationToken, "contracts", own, "--approve").ConfigureAwait(false)).Output);
    }

    private static IReadOnlyList<Diagnostic> Compared(string baseline, string now)
    {
        var file = new SourceFile("f48.agni", now);
        SyntaxTree tree = Parser.Parse(file);
        CheckedFile checkedFile = Checker.Check(tree);
        Check.True(!checkedFile.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(checkedFile.AllDiagnostics));
        return ApprovalLock.Compare(SheetBuilder.Build(tree, null, null, checkedFile), Approved(baseline), file, includeWarnings: true);
    }
}
