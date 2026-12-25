using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;
using Agni.Tests.AgentKit;
using Agni.TestRunner;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.Lines;

internal static class LineToolTests
{
    private static string Repository => FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;

    private static string Skill => Path.Combine(Repository, "skills", "agni");

    [Test]
    private static async Task Lines_are_read_formatted_and_shown_by_the_tools(CancellationToken cancellationToken)
    {
        const string Roles = "choice Role {\n    Staff\n    Manager\n}\n\nchoice Feed {\n    StockFeed\n}\n\n";
        GrammarReader grammar = new(EbnfGrammar.Parse(await File.ReadAllTextAsync(Path.Combine(Skill, "grammar.ebnf"), cancellationToken).ConfigureAwait(false)));
        (string Line, string? Code, bool Grammar)[] rows =
        [
            ("owned \"orders.customer_id\"", null, true),
            ("owned \"orders.customer_id\" also read Staff", null, true),
            ("owned \"notes.person_id\" also change Manager", null, true),
            ("owned \"orders.customer_id\" also read Staff also change Manager", null, true),
            ("owned \"order_line.order_id\" through \"orders.id\"", null, true),
            ("shared \"item\"", null, true),
            ("shared \"Item\"", null, true),
            ("owned \"orders.customer_id\" also write Staff", "AGNI3863", false),
            ("owned \"orders.customer_id\" also change Manager also read Staff", "AGNI3863", false),
            ("owned \"order_line.order_id\" through", "AGNI3863", false),
            ("owned \"order_line.order_id\" through \"orders.id\" also read Staff", "AGNI3863", false),
            ("shared \"item\" also read Staff", "AGNI3863", false),
            ("shared item", "AGNI1106", false),
            ("owned \"orders\"", "AGNI3863", true),
            ("owned \"main.orders.customer_id\"", "AGNI3863", true),
            ("shared \"main.item\"", "AGNI3863", true),
            ("shared \"item {name}\"", "AGNI3863", true),
            ("owned \"orders.customer_id\" also read Nobody", "AGNI3866", true),
            ("owned \"orders.customer_id\" also read Staff, Staff", "AGNI3866", true),
            ("owned \"orders.customer_id\" also read Staff also change Staff", "AGNI3866", true),
        ];
        foreach ((string line, string? code, bool readable) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string source = Roles + line + "\n\nfn main() {}\n";
            CheckedFile file = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile("shop.agni", source)), LinesKit.Web, LinesKit.Root, cancellationToken).ConfigureAwait(false);
            string[] errors = LinesKit.Errors(file.AllDiagnostics);
            Check.SameItems(code is null ? [] : [code], errors, line + "\n" + LinesKit.Shown(file.AllDiagnostics));
            bool syntax = Parser.Parse(new SourceFile("shop.agni", source)).Diagnostics.Count == 0;
            if (syntax)
            {
                Check.Equal(source, Formatter.FormatText(source).Text, "layout of " + line);
            }

            Check.Equal(readable, grammar.Read(source).Accepted, "the grammar reads " + line);
        }

        IReadOnlyDictionary<string, string> words = LinesKit.Parts("tools", "words");
        CheckedFile named = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile("main.agni", words["main.agni"])), LinesKit.Web, LinesKit.Root, cancellationToken).ConfigureAwait(false);
        Check.SameItems([], LinesKit.Errors(named.AllDiagnostics), "shared, also, through, read and change stay names: " + LinesKit.Shown(named.AllDiagnostics));
        foreach (string text in LinesKit.Parts("shop", "shop").Values.Append(words["main.agni"]))
        {
            Check.True(grammar.Read(text).Accepted, grammar.Read(text).Reason);
            Check.Equal(text, Formatter.FormatText(text).Text, "the shop is in the standard layout");
        }

        Check.Equal(LinesKit.Parts("tools", "tidy")["main.agni"], Formatter.FormatText(LinesKit.Parts("tools", "messy")["main.agni"]).Text, "agni fmt tidies the lines");

        JsonNode colours = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(Repository, "integrations", "vscode", "syntaxes", "agni.tmLanguage.json"), cancellationToken).ConfigureAwait(false))!;
        var begin = new Regex((string)colours["repository"]!["tableLine"]!["begin"]!, RegexOptions.None, TimeSpan.FromSeconds(1));
        Check.True(begin.IsMatch("owned \"orders.customer_id\"") && begin.IsMatch("shared \"item\"") && !begin.IsMatch("    shared(1)"), "the editor colours the lines");
        string parameter = colours["repository"]!["database"]!["patterns"]!.AsArray().Select(static p => (string?)p!["match"]).First(static m => m is not null && m.StartsWith("\\$", StringComparison.Ordinal))!;
        Check.True(Regex.IsMatch("$owner", parameter, RegexOptions.None, TimeSpan.FromSeconds(1)), "the editor colours $owner");

        using LinesKit kit = await LinesKit.OpenAsync("tools", words, cancellationToken).ConfigureAwait(false);
        (int edited, string editText) = await CliAsync(cancellationToken, "edit", kit.Main, "insert-function", "--after", "shared \"item\"", "--text", "fn helper() -> Int {\n    return 1\n}").ConfigureAwait(false);
        Check.Equal(0, edited, editText);
        string after = await File.ReadAllTextAsync(kit.Main, cancellationToken).ConfigureAwait(false);
        Check.Contains("shared \"item\"\n\nfn helper() -> Int {", after);
        (int listed, string sheet) = await CliAsync(cancellationToken, "contracts", kit.Main).ConfigureAwait(false);
        Check.Equal(0, listed, sheet);
        Check.Contains("Owned and shared tables:\n   owned \"orders.customer_id\" also read Staff also change Manager\n", sheet);
        Check.Contains("Staff, Manager may each read every row; Manager may change every row.", sheet);
        Check.Contains("A row of order_line belongs to the owner of its orders row", sheet);
        (_, string json) = await CliAsync(cancellationToken, "contracts", kit.Main, "--json").ConfigureAwait(false);
        Check.Equal("shared \"item\"", (string?)JsonNode.Parse(json)!["tableLines"]![2]!["line"], "contracts --json lists the lines");
    }

    [Test]
    private static async Task Programs_without_routes_compile_as_before(CancellationToken cancellationToken)
    {
        using LinesKit kit = await LinesKit.OpenAsync("plain", LinesKit.Parts("tools", "plain"), cancellationToken).ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        string description = Path.Combine(kit.Folder, DatabaseDescription.FileName);
        string saved = await File.ReadAllTextAsync(description, cancellationToken).ConfigureAwait(false);
        Check.True(JsonNode.Parse(saved)!["tables"] is null && JsonNode.Parse(saved)!["foreignKeys"] is null, "no tables are saved for a program without routes:\n" + saved);
        byte[] first = await File.ReadAllBytesAsync(await kit.CompileAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        JsonObject structured = JsonNode.Parse(saved)!.AsObject();
        structured["tables"] = JsonNode.Parse("[{\"name\":\"orders\",\"view\":false,\"columns\":[{\"name\":\"id\",\"type\":\"INTEGER\",\"mayBeEmpty\":false}]}]");
        structured["foreignKeys"] = new JsonArray();
        await File.WriteAllTextAsync(description, structured.ToJsonString(), cancellationToken).ConfigureAwait(false);
        Directory.Delete(Path.Combine(kit.Folder, "bin"), recursive: true);
        byte[] second = await File.ReadAllBytesAsync(await kit.CompileAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        Check.True(first.AsSpan().SequenceEqual(second), "saved tables change nothing in a program without routes");
        foreach (string name in new[] { "RouteCommands", "CurrentAsker" })
        {
            Check.True(!Encoding.UTF8.GetString(first).Contains(name, StringComparison.Ordinal), "a program without routes never calls " + name);
        }

        using LinesKit shop = await LinesKit.OpenAsync("routes", LinesKit.Parts("shop", "shop"), cancellationToken).ConfigureAwait(false);
        (code, _, shown) = await shop.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        await File.WriteAllTextAsync(Path.Combine(shop.Folder, "report.agni"), LinesKit.Parts("tools", "plain")["main.agni"], cancellationToken).ConfigureAwait(false);
        (code, _, shown) = await shop.DatabaseCheckAsync(cancellationToken, "report.agni").ConfigureAwait(false);
        Check.Equal(0, code, shown);
        Check.Contains("\"foreignKeys\"", await File.ReadAllTextAsync(Path.Combine(shop.Folder, DatabaseDescription.FileName), cancellationToken).ConfigureAwait(false));
        string routed = Encoding.UTF8.GetString(await File.ReadAllBytesAsync(await shop.CompileAsync(cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false));
        Check.True(routed.Contains("RouteCommands", StringComparison.Ordinal) && routed.Contains("CurrentAsker", StringComparison.Ordinal), "a program with routes sends checked commands");
    }

    [Test]
    private static async Task A_changed_line_is_checked_again(CancellationToken cancellationToken)
    {
        IReadOnlyDictionary<string, string> files = LinesKit.Parts("shop", "shop");
        using LinesKit kit = await LinesKit.OpenAsync("again", files, cancellationToken).ConfigureAwait(false);
        (int code, _, string shown) = await kit.DatabaseCheckAsync(cancellationToken).ConfigureAwait(false);
        Check.Equal(0, code, shown);
        await ApprovalKit.ApproveAsync(kit.Folder, "main.agni", cancellationToken).ConfigureAwait(false);
        (string Name, string Line, int Exit, string? Found)[] rows =
        [
            ("first check fills the cache", "owned \"orders.customer_id\" also read Staff", 0, null),
            ("staff lose their reading", "owned \"orders.customer_id\"", 1, "get \"/staff/orders\" access Staff"),
            ("staff read again", "owned \"orders.customer_id\" also read Staff", 0, null),
            ("the table is shared", "shared \"orders\"", 1, "orders is shared, so nobody owns the rows of order_line"),
            ("the owner column changes", "owned \"orders.total\" also read Staff", 1, "Guard orders with orders.total = $owner"),
            ("staff lose it again", "owned \"orders.customer_id\" also read Manager", 1, "get \"/staff/orders\" access Staff"),
        ];
        foreach ((string name, string line, int exit, string? found) in rows)
        {
            await kit.WriteAsync(LinesKit.Changed(files, ("main.agni", "owned \"orders.customer_id\" also read Staff", line)), cancellationToken).ConfigureAwait(false);
            (int checkedCode, string output) = await CliAsync(cancellationToken, "check", kit.Main).ConfigureAwait(false);
            Check.Equal(exit, checkedCode, name + ":\n" + output);
            if (found is not null)
            {
                Check.Contains(found, output);
            }

            Diagnostic[] errors = [.. (await kit.LoadAsync(cancellationToken).ConfigureAwait(false)).AllDiagnostics.Where(static d => d.Severity == Severity.Error)];
            Check.Equal(exit != 0, errors.Length > 0, name + " in the compiler");
        }

        Check.True(Directory.Exists(Path.Combine(kit.Folder, ".agni", "cache")), "the proof cache was used");
    }

    [Test]
    private static async Task Guides_and_samples_cover_every_line_code(CancellationToken cancellationToken)
    {
        string web = await File.ReadAllTextAsync(Path.Combine(Skill, "WEB.md"), cancellationToken).ConfigureAwait(false);
        string errors = await File.ReadAllTextAsync(Path.Combine(Skill, "WEB-ERRORS.md"), cancellationToken).ConfigureAwait(false);
        string overview = await File.ReadAllTextAsync(Path.Combine(Skill, "SKILL.md"), cancellationToken).ConfigureAwait(false);
        Check.Contains("](WEB.md#say-whose-rows-a-route-reaches)", overview);
        Check.Contains("](WEB.md#say-whose-rows-a-route-reaches)", errors);
        int section = web.IndexOf("\n## Say whose rows a route reaches\n", StringComparison.Ordinal);
        Check.True(section > 0, "WEB.md has a section on owned and shared tables");
        int start = web.IndexOf("```agni\n", section, StringComparison.Ordinal) + "```agni\n".Length;
        string example = web[start..web.IndexOf("```\n", start, StringComparison.Ordinal)];
        GrammarReader grammar = new(EbnfGrammar.Parse(await File.ReadAllTextAsync(Path.Combine(Skill, "grammar.ebnf"), cancellationToken).ConfigureAwait(false)));
        Check.True(grammar.Read(example).Accepted, grammar.Read(example).Reason);
        Check.Equal(example, Formatter.FormatText(example).Text, "layout of the example");
        IReadOnlyDictionary<string, string> shop = LinesKit.Parts("shop", "shop");
        foreach (string line in example.Split('\n').Where(static line => line.StartsWith("owned ", StringComparison.Ordinal) || line.StartsWith("shared ", StringComparison.Ordinal)))
        {
            Check.Contains(line + "\n", shop["main.agni"]);
        }

        string samples = Path.Combine(Repository, "tests", "F04-diagnostics", "Samples");
        DiagnosticCodeInfo[] codes =
        [
            TableLineCodes.TableLineWrong, TableLineCodes.TableLineOutsideWebProgram, TableLineCodes.TableDeclaredTwice, TableLineCodes.TableLineRoleWrong,
            TableLineCodes.TableNotDeclared, TableLineCodes.OwnerOutsideRoutes, TableLineCodes.OwnerOnOpenRoute, TableLineCodes.DatabaseTablesMissing,
            TableLineCodes.TableLineNotInStructure, TableLineCodes.RouteCommandListValue,
        ];
        string before = await File.ReadAllTextAsync(Path.Combine(Repository, "tests", "F31-parallel", "sample-diagnostics-before.txt"), cancellationToken).ConfigureAwait(false);
        int last = -1;
        for (int i = 0; i < codes.Length; i++)
        {
            string code = "AGNI" + (3863 + i).ToString(CultureInfo.InvariantCulture);
            Check.Equal(code, codes[i].Code, "code " + i);
            int listed = DiagnosticCodes.All.ToList().IndexOf(codes[i]);
            Check.True(listed > last, code + " is listed in number order");
            last = listed;
            Check.Contains("| `" + code + "` |", errors);
            string[] found = Directory.GetFiles(samples, code + "-*.agni");
            Check.Equal(1, found.Length, "one sample for " + code);
            Check.True(File.Exists(Path.ChangeExtension(found[0], ".expected.json")), "expected result of " + code);
            Check.Contains("F04-diagnostics/Samples/" + Path.GetFileName(found[0]) + " => ", before);
        }

        string map = await File.ReadAllTextAsync(Path.Combine(Repository, "feature-map.json"), cancellationToken).ConfigureAwait(false);
        Check.Contains("\"web-tests\": [\"F49-web-groundwork\", \"F51-routes\", \"F53-access-lines\"]", map);
    }

    private static async Task<(int Code, string Output)> CliAsync(CancellationToken cancellationToken, params string[] arguments)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        int code = await AgniCommandLine.RunAsync(arguments, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString() + error);
    }
}
