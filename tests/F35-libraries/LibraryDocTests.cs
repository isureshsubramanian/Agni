using System.Text.Json;
using Agni.Cli;
using Agni.TestRunner;
using Agni.Tests.Foundation;

namespace Agni.Tests.Libraries;

internal static class LibraryDocTests
{
    [Test]
    private static async Task Agni_doc_writes_a_markdown_and_json_reference_of_a_sample_library(CancellationToken cancellationToken)
    {
        (string Label, Func<string, CancellationToken, Task> CheckCase)[] rows =
        [
            ("Markdown reference of a sample library", Markdown_reference),
            ("JSON reference on standard output", Json_reference),
            ("library reference and verify use package verdicts", Library_verdicts),
            ("library approval records an unproved interface-dependent promise as Guarded", Library_approval),
            ("a waiting function is shown as async in the reference and the contract sheet", Waiting_function),
        ];
        foreach ((string label, Func<string, CancellationToken, Task> checkCase) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string folder = Repo.NewTempFolder("doc");
            try
            {
                await checkCase(folder, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException(label + ": " + failure.Message, failure);
            }
            finally
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    private static async Task<(int Code, string Out, string Err)> AgniAsync(CancellationToken cancellationToken, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = await AgniCommandLine.RunAsync(args, output, error, cancellationToken).ConfigureAwait(false);
        return (code, output.ToString().ReplaceLineEndings("\n"), error.ToString().ReplaceLineEndings("\n"));
    }

    private static async Task<string> WriteLibraryAsync(string folder, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, "shop.agni");
        await File.WriteAllTextAsync(path, LibraryContractTests.Library, cancellationToken).ConfigureAwait(false);
        return path;
    }

    private static async Task Markdown_reference(string folder, CancellationToken cancellationToken)
    {
        string path = await WriteLibraryAsync(folder, cancellationToken).ConfigureAwait(false);
        string written = Path.Combine(folder, "doc", "shop.md");
        (int code, string output, string error) = await AgniAsync(cancellationToken, "doc", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code: " + error);
        Check.Contains("Wrote the reference of shop to ", output);
        byte[] first = await File.ReadAllBytesAsync(written, cancellationToken).ConfigureAwait(false);
        string markdown = System.Text.Encoding.UTF8.GetString(first);
        string[] expected =
        [
            "# shop\n",
            "## Functions\n\n### clamp\n\n```agni\npub fn clamp(n: Int, low: Int, high: Int) -> Int\n```\n\nKeeps a number inside the range from low to high.\n",
            "- `requires low <= high` (",
            "  Reading: low is at most high\n",
            "- `ensures result >= low and result <= high` (Proved)\n  Reading: the result is from low to high\n",
            "### take",
            "### Order.size",
            "## Records and choices\n\n### record Order\n\n```agni\npub record Order\n```\n\nFields:\n\n- `item: Text`\n- `count: Quantity`\n",
            "### choice Size",
            "- `Large(extra: Int)`",
            "## Interfaces\n\n### Shape",
            "#### Shape.area",
            "- `ensures result >= 0.0` (Guarded)\n  Reading: ",
            "## Type rules",
            "Quantity is from 1 to 1,000",
            "## Keeper rules\n\n### keeper Stock\n\n- `invariant on_hand >= 0`\n  Reading: on\\_hand is at least 0\n",
        ];
        foreach (string part in expected)
        {
            Check.Contains(part, markdown);
        }

        Check.True(markdown.IndexOf("### clamp", StringComparison.Ordinal) < markdown.IndexOf("### take", StringComparison.Ordinal), "pub functions in file order");
        foreach (string hidden in new[] { "helper", "Hidden", "Inside", "secret" })
        {
            Check.DoesNotContain(hidden, markdown);
        }

        Check.DoesNotContain(new string('/', 2), markdown);
        (int again, _, _) = await AgniAsync(cancellationToken, "doc", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, again, "second run");
        byte[] second = await File.ReadAllBytesAsync(written, cancellationToken).ConfigureAwait(false);
        Check.True(first.SequenceEqual(second), "same input gives identical bytes");
        string other = Path.Combine(folder, "out", "reference.md");
        (int outCode, _, _) = await AgniAsync(cancellationToken, "doc", path, "--out", other).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, outCode, "--out exit code");
        byte[] elsewhere = await File.ReadAllBytesAsync(other, cancellationToken).ConfigureAwait(false);
        Check.True(first.SequenceEqual(elsewhere), "--out writes the same reference");
        (int folderCode, _, string folderError) = await AgniAsync(cancellationToken, "doc", path, "--out", folder).ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, folderCode, "--out naming a folder is a usage error");
        Check.Contains("is a folder, not a file", folderError);
        string broken = Path.Combine(folder, "broken.agni");
        await File.WriteAllTextAsync(broken, "pub fn f() -> Int {\n    return missing\n}\n", cancellationToken).ConfigureAwait(false);
        (int brokenCode, _, string brokenError) = await AgniAsync(cancellationToken, "doc", broken).ConfigureAwait(false);
        Check.Equal(ExitCodes.Failures, brokenCode, "a file with errors");
        Check.Contains("error AGNI", brokenError);
        Check.True(!File.Exists(Path.Combine(folder, "doc", "broken.md")), "no reference is written for a file with errors");
    }

    private static async Task<string> WriteUnsureLibraryAsync(string folder, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, "shop.agni");
        await File.WriteAllTextAsync(path, LibraryCallerTests.UnsureInterfaceLibrary, cancellationToken).ConfigureAwait(false);
        await File.WriteAllTextAsync(Path.Combine(folder, "agni.toml"),
            "name = \"shop\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A shop.\"\n", cancellationToken).ConfigureAwait(false);
        return path;
    }

    private static async Task Library_verdicts(string folder, CancellationToken cancellationToken)
    {
        string path = await WriteUnsureLibraryAsync(folder, cancellationToken).ConfigureAwait(false);
        (int packed, _, string packError) = await AgniAsync(cancellationToken, "build", path, "--pack").ConfigureAwait(false);
        Check.Equal(0, packed, packError);
        (int viewed, string package, string viewError) = await AgniAsync(cancellationToken, "contracts", Path.Combine(folder, "bin", "shop.1.0.0.nupkg"), "--json").ConfigureAwait(false);
        Check.Equal(0, viewed, viewError);
        (int documented, string docs, string docError) = await AgniAsync(cancellationToken, "doc", path, "--json").ConfigureAwait(false);
        Check.Equal(0, documented, docError);
        using JsonDocument recorded = JsonDocument.Parse(package);
        using JsonDocument reference = JsonDocument.Parse(docs);
        foreach (JsonElement view in new[] { recorded.RootElement.GetProperty("contract"), reference.RootElement })
        {
            CheckCostGuarded(view);
            Check.Equal("Guarded", view.GetProperty("interfaces")[0].GetProperty("members")[0].GetProperty("promises")[0].GetProperty("verdict").GetString());
        }

        (int verified, string verdicts, string verifyError) = await AgniAsync(cancellationToken, "verify", path).ConfigureAwait(false);
        Check.Equal(0, verified, verifyError);
        Check.Contains("not sure  cost  ensures result >= 0", verdicts);
    }

    private static async Task Library_approval(string folder, CancellationToken cancellationToken)
    {
        string path = await WriteUnsureLibraryAsync(folder, cancellationToken).ConfigureAwait(false);
        (int listed, string sheet, string listError) = await AgniAsync(cancellationToken, "contracts", path, "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, listed, listError);
        using JsonDocument contracts = JsonDocument.Parse(sheet);
        CheckCostGuarded(contracts.RootElement);

        (int approved, _, string approveError) = await AgniAsync(cancellationToken, "contracts", path, "--approve").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, approved, approveError);
        string baseline = await File.ReadAllTextAsync(Path.Combine(folder, "shop.baseline.json"), cancellationToken).ConfigureAwait(false);
        using JsonDocument approval = JsonDocument.Parse(baseline);
        CheckCostGuarded(approval.RootElement);

        (int checkedCode, string output, string checkError) = await AgniAsync(cancellationToken, "check", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, checkedCode, checkError);
        Check.Contains("Promises: 2 of 5 promises proved;", output);
    }

    private static async Task Waiting_function(string folder, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, "shop.agni");
        await File.WriteAllTextAsync(path, LibraryCallerTests.WaitLibrary, cancellationToken).ConfigureAwait(false);
        (int code, string json, string error) = await AgniAsync(cancellationToken, "doc", path, "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, error);
        using JsonDocument reference = JsonDocument.Parse(json);
        string?[] headers = [.. reference.RootElement.GetProperty("functions").EnumerateArray().Select(static f => f.GetProperty("header").GetString())];
        Check.Contains("pub async fn later(n: Int) -> Int", string.Join('\n', headers));
        Check.Contains("pub async fn pause()", string.Join('\n', headers));
        (int written, _, string writeError) = await AgniAsync(cancellationToken, "doc", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, written, writeError);
        string markdown = await File.ReadAllTextAsync(Path.Combine(folder, "doc", "shop.md"), cancellationToken).ConfigureAwait(false);
        Check.Contains("pub async fn later(n: Int) -> Int", markdown);
        (int listed, string sheet, string listError) = await AgniAsync(cancellationToken, "contracts", path).ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, listed, listError);
        Check.Contains("pub async fn later(n: Int) -> Int", sheet);
    }

    private static void CheckCostGuarded(JsonElement view)
    {
        JsonElement cost = view.GetProperty("functions").EnumerateArray().Single(static f => f.GetProperty("name").GetString() == "cost");
        JsonElement promise = cost.GetProperty("promises").EnumerateArray().Single(static p => p.GetProperty("text").GetString() == "ensures result >= 0");
        Check.Equal("Guarded", promise.GetProperty("verdict").GetString());
    }

    private static async Task Json_reference(string folder, CancellationToken cancellationToken)
    {
        string path = await WriteLibraryAsync(folder, cancellationToken).ConfigureAwait(false);
        (int code, string output, string error) = await AgniAsync(cancellationToken, "doc", path, "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, code, "exit code: " + error);
        Check.True(!Directory.Exists(Path.Combine(folder, "doc")), "--json writes no file");
        using (JsonDocument document = JsonDocument.Parse(output))
        {
            JsonElement root = document.RootElement;
            Check.Equal("doc", root.GetProperty("command").GetString(), "command");
            Check.Equal("shop", root.GetProperty("library").GetString(), "library");
            JsonElement[] functions = [.. root.GetProperty("functions").EnumerateArray()];
            Check.SameItems(["clamp", "take", "Order.size"], functions.Select(static f => f.GetProperty("name").GetString()!), "pub functions in file order");
            Check.SameItems(["Keeps a number inside the range from low to high."], functions[0].GetProperty("intent").EnumerateArray().Select(static i => i.GetString()!), "intent line");
            JsonElement ensures = functions[0].GetProperty("promises")[1];
            Check.Equal("ensures result >= low and result <= high", ensures.GetProperty("text").GetString(), "promise text");
            Check.Equal("the result is from low to high", ensures.GetProperty("reading").GetString(), "plain reading");
            Check.Equal("Proved", ensures.GetProperty("verdict").GetString(), "verdict from verify");
            Check.SameItems(["record Order", "choice Size"], root.GetProperty("types").EnumerateArray()
                .Select(static t => t.GetProperty("kind").GetString() + " " + t.GetProperty("name").GetString()), "pub records and choices");
            Check.SameItems(["Order.size"], root.GetProperty("types")[0].GetProperty("functions").EnumerateArray().Select(static f => f.GetString()!), "record functions");
            JsonElement shape = root.GetProperty("interfaces")[0];
            Check.Equal("Shape", shape.GetProperty("name").GetString(), "pub interface");
            Check.Equal(1, root.GetProperty("interfaces").GetArrayLength(), "pub interfaces only");
            Check.Equal("ensures result >= 0.0", shape.GetProperty("members")[0].GetProperty("promises")[0].GetProperty("text").GetString(), "interface promise");
            Check.True(root.GetProperty("typeRules").EnumerateArray().Any(static r => r.GetProperty("reading").GetString()!.Contains("Quantity is from 1 to 1,000", StringComparison.Ordinal)), "type rule reading");
            Check.Equal("on_hand is at least 0", root.GetProperty("keeperRules")[0].GetProperty("reading").GetString(), "keeper rule reading");
        }

        (int again, string second, _) = await AgniAsync(cancellationToken, "doc", path, "--json").ConfigureAwait(false);
        Check.Equal(ExitCodes.Success, again, "second run");
        Check.Equal(output, second, "same input gives identical JSON");
        (int usage, _, _) = await AgniAsync(cancellationToken, "doc", path, "--json", "--out", Path.Combine(folder, "x.md")).ConfigureAwait(false);
        Check.Equal(ExitCodes.Usage, usage, "--json with --out is a usage error");
    }
}
