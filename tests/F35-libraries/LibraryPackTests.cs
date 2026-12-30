using System.IO.Compression;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agni.Kernel;
using Agni.SpecQuality;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.Libraries;

internal static class LibraryPackTests
{
    private static readonly string Note = new('/', 2);

    private const string Project = "name = \"shop\"\nversion = \"1.2.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n\n[packages]\nHumanizer = \"2.14.1\"\n";

    private static readonly string Source =
        Note + " Keeps a number inside the range from low to high.\n"
        + "pub fn clamp(n: Int, low: Int, high: Int) -> Int\n    requires low <= high\n    ensures result >= low and result <= high\n{\n"
        + "    if n < low {\n        return low\n    }\n    if n > high {\n        return high\n    }\n    return n\n}\n\n"
        + Note + " Gives a number one larger, kept below the top.\n"
        + "pub fn next(n: Int) -> Int\n    requires n < 1000\n    ensures result > n\n{\n    return n + 1\n}\n";

    [Test(TimeoutSeconds = 120)]
    private static async Task Pack_writes_what_the_package_holds(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("what the package holds", Package_holds_the_library_sources_and_certificates),
            ("the contract read back from the built library", Contract_reads_back_from_the_built_library),
            ("a library without main builds", Library_without_main_builds),
            ("the web library is called Agni.Web and used as web", The_web_library_is_used_as_web),
            ("same sources in two folders give identical packages", Same_sources_in_two_folders_give_identical_packages),
            ("a Broken promise refuses the library build", Broken_promise_refuses_the_library_build),
            ("only range fits outside tests can refuse a library build", async token =>
            {
                using CliKit kit = await LibraryAsync("test-range-fit", token).ConfigureAwait(false);
                const string qty = "type Qty = Int where value > 0\n";
                const string fit = " { var n = 0\n let q: Qty = n\n print(\"{q}\") }\n";
                (string Declaration, bool Builds)[] cases =
                [
                    ("test \"fit\"", true),
                    ("fn fit()", false),
                ];
                foreach (var (declaration, builds) in cases)
                {
                    await kit.WriteAsync("shop.agni", qty + declaration + fit, token).ConfigureAwait(false);
                    foreach (string[] command in new[] { new[] { "build", "shop.agni" }, ["build", "shop.agni", "--pack"] })
                    {
                        ProcessResult result = await kit.AgniAsync(token, command).ConfigureAwait(false);
                        Check.Equal(builds ? 0 : 1, result.ExitCode, result.Output + result.Error);
                        if (builds)
                        {
                            Check.Contains("Built the library shop", result.Output);
                        }
                        else
                        {
                            Check.Contains("AGNI3630", result.Error);
                            Check.Contains("value fits Qty where value > 0", result.Error);
                        }
                    }
                }
            }),
            ("test calls and test-local functions cannot refuse a library build", async token =>
            {
                using CliKit kit = await LibraryAsync("test-only-checks", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\n"
                    + "fn positive(n: Int) -> Int\n requires n > 0\n{ return n }\n"
                    + "test \"requires\" { print(\"{positive(0)}\") }\n"
                    + "test \"lambda\" { let fit = fn(n: Int) -> Qty { return n }\n print(\"{fit(0)}\") }\n"
                    + "test \"assert\" { assert false }\n"
                    + "test \"arithmetic\" { var zero = 0\n print(\"{1 / zero}\") }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(0, result.ExitCode, result.Output + result.Error);
                Check.Contains("Packed shop", result.Output);
                Check.DoesNotContain("AGNI3630", result.Error);
            }),
            ("a leading test does not hide helpers used by library code", async token =>
            {
                using CliKit kit = await LibraryAsync("test-before-library-code", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "test \"first\" { print(\"ok\") }\n"
                    + "fn find() -> Bool\n ensures result\n{ let items = [1, 2]\n return items.contains(0) }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("in find, the promise 'ensures result' is Broken", result.Error);
            }),
            ("a Broken range fit refuses the library build", async token =>
            {
                using CliKit kit = await LibraryAsync("broken-range-fit", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "pub type Qty = Int where value > 0\n"
                    + Note + " Converts a number to a quantity.\npub fn as_qty(n: Int) -> Qty { return n }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("value fits Qty where value > 0", result.Error);
                Check.DoesNotContain("Packed shop", result.Output);
            }),
            ("a range fit stop in a requires refuses the library build", async token =>
            {
                using CliKit kit = await LibraryAsync("broken-requires-fit", token).ConfigureAwait(false);
                await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\nfn take(q: Qty) -> Int { return q }\n"
                    + Note + " Checks a quantity.\npub fn under_limit(x: Int) -> Int\n    requires x <= 0\n    requires take(x) <= 10\n{ return x }\n", token).ConfigureAwait(false);
                ProcessResult result = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(1, result.ExitCode, result.Output + result.Error);
                Check.Contains("AGNI3630", result.Error);
                Check.Contains("value fits Qty where value > 0", result.Error);
                Check.DoesNotContain("Packed shop", result.Output);
            }),
            ("a private range in a public signature is rejected on the library alone", Private_range_is_rejected),
            ("an unsupported parameter refuses the package", Unsupported_parameter_refuses_the_package),
            ("a mutating record function refuses the package", Mutating_record_function_refuses_the_package),
            ("an async record function refuses the package", Async_record_function_refuses_the_package),
            ("public record function names cannot clash in a package", Record_function_name_clash_refuses_the_package),
            ("an ambiguous DLL entry reports both source locations", async token =>
            {
                using CliKit kit = await LibraryAsync("ambiguous-dll-entry", token).ConfigureAwait(false);
                string record = "record Line {\n    qty: Int\n    "
                    + Note + " Returns the quantity.\n    pub fn total() -> Int { return qty }\n}\n";
                await kit.WriteAsync("shop.agni", "use other\npub " + record.Replace("record Line", "record Line_x", StringComparison.Ordinal), token).ConfigureAwait(false);
                await kit.WriteAsync("other.agni", record.Replace("fn total", "fn x_total", StringComparison.Ordinal), token).ConfigureAwait(false);
                const string message = "error AGNI3627: The contract of shop 1.2.0 cannot be imported. The public function 'Line_x.total' has no unique DLL entry.";
                ProcessResult text = await kit.AgniAsync(token, "build", "shop.agni", "--pack").ConfigureAwait(false);
                Check.Equal(2, text.ExitCode, text.Output + text.Error);
                Check.Contains("shop.agni:5:5: " + message, text.Error);
                Check.Contains("other.agni:4:5: " + message, text.Error);
                ProcessResult msbuild = await kit.AgniAsync(token, "build", "shop.agni", "--pack", "--msbuild").ConfigureAwait(false);
                Check.Equal(2, msbuild.ExitCode, msbuild.Output + msbuild.Error);
                Check.Contains("shop.agni(5,5): " + message, msbuild.Error);
                Check.Contains("other.agni(4,5): " + message, msbuild.Error);
                Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
            }),
            ("a record promise cannot refer to a private helper", Private_record_promise_refuses_the_package),
            ("a long library name with List in its signatures packs", Long_name_with_lists_packs),
            ("a two-file library gives identical packages in two folders", Two_file_library_is_identical_in_two_folders),
            ("a refused pack writes nothing into bin/", Refused_pack_writes_nothing),
            ("names of a used library stay apart from the program's own names", Library_names_stay_apart),
        ];
        foreach ((string label, Func<CancellationToken, Task> checkCase) in rows)
        {
            await TestRows.RunAsync(label, checkCase, cancellationToken).ConfigureAwait(false);
        }
    }

    private static readonly string[] LibraryModules = ["sql", "sqlite"];

    private static async Task Library_names_stay_apart(CancellationToken cancellationToken)
    {
        const string Use = "use package \"Agni.Sql\"\nuse package \"Agni.Sqlite\"\n\n";
        const string Open = "async fn main() {\n    let opened: Result<sql.Database, sql.DbError> = await sqlite.open()\n    match opened {\n"
            + "        Ok(_) => print(\"unexpected connection\")\n        Err(e) => print(\"open {e}\")\n    }\n}\n";
        const string Missing = "open Set DATABASE_URL to the database address.\n";
        const string Mine = "record Note {\n    kind: Text\n    message: Text\n}\n\n";
        (string Name, string Source, string Command, int Exit, string Expected)[] rows =
        [
            ("a library error prints its message", Use + Open, "run", 0, Missing),
            ("a program record with the fields of a library error prints as a record", Use + Mine + Open.Replace("async fn main() {\n", "async fn main() {\n    let note = Note(kind: \"k\", message: \"m\")\n    print(\"{note}\")\n", StringComparison.Ordinal), "run", 0,
                "Note(kind: \"k\", message: \"m\")\n" + Missing),
            ("a program record named like the error of a library it does not use prints as a record", "record RedisError {\n    kind: Text\n    message: Text\n}\n\nfn main() {\n    let note = RedisError(kind: \"k\", message: \"m\")\n    print(\"{note}\")\n}\n", "run", 0,
                "RedisError(kind: \"k\", message: \"m\")\n"),
            ("a program record named like the error of a used library is refused", Use + "record DbError {\n    kind: Text\n    message: Text\n}\n\n" + Open, "check", 1,
                "'DbError' is the error type of the library 'sql'"),
            ("a program record named like the handle of a used library keeps its own meaning", Use + "record Database {\n    n: Int\n}\n\nfn show(d: Database) -> Int { return d.n }\n\n"
                + Open.Replace("    let opened", "    print(\"{show(Database(n: 3))}\")\n    let opened", StringComparison.Ordinal), "run", 0, "3\n" + Missing),
            ("a variable named like a used library is refused", Use + Open.Replace("let opened", "let sql = 1\n    let opened", StringComparison.Ordinal), "check", 1,
                "'sql' is already the name of a library used by this file"),
            ("a parameter named like a used library is refused", Use + "fn show(sql: Int) -> Int { return sql }\n\n" + Open, "check", 1,
                "'sql' is already the name of a library used by this file"),
            ("a function named like a used library is refused", Use + "fn sql() -> Int { return 1 }\n\n" + Open, "check", 1,
                "'sql' is already the name of a library used by this file"),
            ("a module named like a used library is refused", Use + "use sql\n\n" + Open, "check", 1,
                "'sql' is already the name of a library used by this file"),
            ("a module named like the library that opens is refused", Use + "use sqlite\n\n" + Open, "check", 1,
                "'sqlite' is already the name of a library used by this file"),
        ];
        foreach (var row in rows)
        {
            await TestRows.RunAsync(row.Name, async token =>
            {
                using CliKit kit = CliKit.Open("library-names");
                string source = row.Source;
                foreach (string module in LibraryModules.Where(name => source.Contains($"use {name}\n", StringComparison.Ordinal)))
                {
                    await kit.WriteAsync(module + ".agni", Note + " Gives one.\npub fn one() -> Int { return 1 }\n", token).ConfigureAwait(false);
                }

                if (source.StartsWith(Use, StringComparison.Ordinal))
                {
                    await kit.WriteAsync("agni.toml", "name = \"shop\"\n[database]\nkind = \"sqlite\"\n", token).ConfigureAwait(false);
                }

                await kit.WriteAsync("main.agni", source, token).ConfigureAwait(false);
                ProcessResult result = await ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Agni.Tests.Tooling.Agni.Program, row.Command, "main.agni"],
                    kit.Folder, new Dictionary<string, string?>(StringComparer.Ordinal) { ["DATABASE_URL"] = null }, token).ConfigureAwait(false);
                result = new ProcessResult(result.ExitCode, result.Output.ReplaceLineEndings("\n"), result.Error.ReplaceLineEndings("\n"));
                Check.Equal(row.Exit, result.ExitCode, result.Output + result.Error);
                Check.Contains(row.Expected, result.Output + result.Error);
                Check.DoesNotContain("internal error", result.Output + result.Error);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Private_range_is_rejected(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("private-range", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "type Qty = Int where value > 0\n"
            + "pub record Line { qty: Qty }\n"
            + Note + " Keeps the quantity.\npub fn keep_qty(q: Qty) -> Int { return q }\n", cancellationToken).ConfigureAwait(false);
        foreach (string[] command in new[] { new[] { "check", "shop.agni" }, ["verify", "shop.agni"], ["build", "shop.agni"], ["build", "shop.agni", "--pack"] })
        {
            ProcessResult result = await kit.AgniAsync(cancellationToken, command).ConfigureAwait(false);
            Check.Equal(1, result.ExitCode, result.Output + result.Error);
            Check.Contains("AGNI3564: The private type 'Qty' cannot appear in a public function's signature.", result.Error);
            Check.Contains("AGNI3564: The private type 'Qty' cannot appear in a public record's field.", result.Error);
        }
    }

    private static async Task Unsupported_parameter_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("unsupported-parameter", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Note + " Ignores an optional count.\npub fn ignore_count(n: Int?) -> Int { return 0 }\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.True(result.ExitCode != 0, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("The parameter 'n: Int?' of 'ignore_count' cannot be imported.", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Mutating_record_function_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("mutating-record", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "pub record Line {\n    qty: Int\n    "
            + Note + " Resets the quantity.\n    pub mut fn reset() { qty = 0 }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("shop.agni:4:5: error AGNI3627:", result.Error);
        Check.Contains("Line.reset", result.Error);
        Check.Contains("make it a non-mutating 'pub fn'", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Async_record_function_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("async-record", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "foreign \"System.Threading.Tasks.Task\" {\n    async fn Delay(milliseconds: Int)\n}\n\npub record Line {\n    qty: Int\n    "
            + Note + " Waits, then returns the quantity.\n    pub async fn total() -> Int {\n        await Delay(1)\n        return qty\n    }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("Packages cannot expose async record functions. Remove 'pub' from 'Line.total', or make it synchronous.", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Record_function_name_clash_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("record-name-clash", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "use other\npub record Line_x {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn total() -> Int { return qty }\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("other.agni", "pub record Line {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn x_total() -> Int { return qty }\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("Line.x_total at other.agni:4", result.Error);
        Check.Contains("Line_x.total at shop.agni:5", result.Error);
        Check.Contains("same .NET name 'Line_x_total'. Rename one", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Private_record_promise_refuses_the_package(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("private-record-promise", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", "fn minimum() -> Int { return 0 }\npub record Line {\n    qty: Int\n    "
            + Note + " Returns the quantity.\n    pub fn total() -> Int\n        requires qty >= minimum()\n    { return qty }\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, result.ExitCode, result.Output + result.Error);
        Check.Contains("AGNI3627", result.Error);
        Check.Contains("shop.agni:6:9: error AGNI3627:", result.Error);
        Check.Contains("A promise of 'Line.total' uses the private function 'minimum'", result.Error);
        Check.Contains("Make 'minimum' pub, or write the promise without it.", result.Error);
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package is written");
    }

    private static async Task Long_name_with_lists_packs(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("long-name-lists");
        await kit.WriteAsync("agni.toml", "name = \"pricing\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("pricing.agni", "pub type Qty = Int where value >= 1 and value <= 1000\n\n"
            + "pub record Basket {\n    counts: List<Int>\n}\n\n"
            + "pub choice Off {\n    NoOff\n    Dots(xs: List<Int>)\n}\n\n"
            + Note + " Counts items.\npub fn count(xs: List<Qty>) -> Int {\n    return xs.length\n}\n\n"
            + Note + " Counts words.\npub fn words(xs: List<Text>) -> Int {\n    return xs.length\n}\n\n"
            + Note + " Counts rows.\npub fn rows(xs: List<List<Int>>) -> Int {\n    return xs.length\n}\n\n"
            + Note + " Counts the basket.\npub fn size(b: Basket, o: Off) -> Int {\n    return b.counts.length\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult packed = await kit.AgniAsync(cancellationToken, "build", "pricing.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
        Check.Contains("Packed pricing 1.0.0 into bin/pricing.1.0.0.nupkg.", packed.Output);
    }

    private static async Task Two_file_library_is_identical_in_two_folders(CancellationToken cancellationToken)
    {
        string units = "pub type Qty = Int where value >= 1 and value <= 1000\n\npub record Line {\n    name: Text\n    qty: Qty\n}\n\n"
            + Note + " Makes a quantity from a count.\npub fn qty(n: Int) -> Qty\n    requires n >= 1 and n <= 1000\n{\n    return n\n}\n";
        string store = "use units\nuse orders\n\npub interface Counted {\n    " + Note + " Gives a size.\n    fn size_of() -> units.Qty\n        ensures result < 10\n}\n\n" + Note + " Makes a line.\npub fn line(name: Text, q: units.Qty) -> units.Line {\n    return units.Line(name: name, qty: q)\n}\n\n"
            + Note + " Counts the lines.\npub fn count(lines: List<units.Line>) -> Int {\n    return lines.length\n}\n\n"
            + Note + " Keeps a quantity below ten.\npub fn keep(q: units.Qty) -> Int\n    requires q < 10\n    ensures result == q\n{\n    return q\n}\n";
        string orders = "pub record Box {\n    qty: Int\n}\n\n" + Note + " Gives the box's count.\npub fn get(units: Box) -> Int\n    ensures result == units.qty\n{\n    return units.qty\n}\n";
        units += "\n" + Note + " Tells whether a quantity is below a limit.\npub fn below(q: Qty, limit: Int) -> Bool {\n    return q < limit\n}\n";
        using CliKit first = CliKit.Open("two-file-here");
        using CliKit second = CliKit.Open("two-file-somewhere-else-much-deeper");
        foreach (CliKit kit in new[] { first, second })
        {
            await kit.WriteAsync("agni.toml", "name = \"store\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n", cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("units.agni", units, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("orders.agni", orders, cancellationToken).ConfigureAwait(false);
            await kit.WriteAsync("store.agni", store, cancellationToken).ConfigureAwait(false);
            string entry = ReferenceEquals(kit, first) ? "store.agni" : Path.Combine(kit.Folder, OperatingSystem.IsWindows() ? "STORE.agni" : "store.agni");
            ProcessResult packed = await kit.AgniAsync(cancellationToken, "build", entry, "--pack").ConfigureAwait(false);
            Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
        }

        foreach (string file in new[] { "store.dll", "store.pdb", "store.1.0.0.nupkg" })
        {
            byte[] here = await File.ReadAllBytesAsync(Path.Combine(first.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            byte[] there = await File.ReadAllBytesAsync(Path.Combine(second.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            Check.True(here.AsSpan().SequenceEqual(there), file + " is byte-identical in both folders");
        }

        byte[] dll = await File.ReadAllBytesAsync(Path.Combine(first.Folder, "bin", "store.dll"), cancellationToken).ConfigureAwait(false);
        Check.True(dll.AsSpan().IndexOf(Encoding.Unicode.GetBytes("units.agni")) >= 0, "a stop in the second file names it");
        Check.True(dll.AsSpan().IndexOf(Encoding.Unicode.GetBytes(first.Folder)) < 0, "the DLL holds no folder of the build machine");
        Check.True(dll.AsSpan().IndexOf(Encoding.UTF8.GetBytes(first.Folder)) < 0, "the DLL holds no folder of the build machine in UTF-8");
        byte[] pdb = await File.ReadAllBytesAsync(Path.Combine(first.Folder, "bin", "store.pdb"), cancellationToken).ConfigureAwait(false);
        Check.True(pdb.AsSpan().IndexOf(Encoding.UTF8.GetBytes(first.Folder)) < 0, "the debug information holds no folder of the build machine");
        LibraryContract contract = LibraryAssemblies.ReadContract(Path.Combine(first.Folder, "bin", "store.dll")).Contract!;
        Check.SameItems(["pub fn below(q: Qty, limit: Int) -> Bool", "pub fn count(lines: List<Line>) -> Int", "pub fn get(units: Box) -> Int", "pub fn keep(q: Qty) -> Int", "pub fn line(name: Text, q: Qty) -> Line", "pub fn qty(n: Int) -> Qty"],
            contract.Functions.Select(static f => f.Header).Order(StringComparer.Ordinal), "the other file's types are named as the package shows them");
        Check.Equal("requires q < 10", contract.Functions.Single(static f => f.Name == "keep").Promises[0].Text, "a same-file promise on an exported type is kept");
        Check.Equal("ensures result == units.qty", contract.Functions.Single(static f => f.Name == "get").Promises[0].Text, "a parameter named like another file keeps its field access");
        Check.Equal("ensures result < 10", contract.Interfaces.Single().Members.Single().Promises[0].Text, "a same-file interface promise is kept");
        foreach (var (original, foreign) in new[] { ("requires q < 10", "requires units.below(q, 10)"), ("ensures result < 10", "ensures units.below(result, 10)") })
        {
            await TestRows.RunAsync(foreign, async ct =>
            {
                await first.WriteAsync("store.agni", store.Replace(original, foreign, StringComparison.Ordinal), ct).ConfigureAwait(false);
                ProcessResult refused = await first.AgniAsync(ct, "build", "store.agni", "--pack").ConfigureAwait(false);
                Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
                Check.Contains("AGNI3627: The promise '" + foreign + "'", refused.Error);
                Check.Contains("from another file or package", refused.Error);
            }, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task Refused_pack_writes_nothing(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("refused-pack");
        await kit.WriteAsync("agni.toml", "name = \"kmap\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("kmap.agni", Note + " Counts the prices.\npub fn size(prices: Map<Text, Int>) -> Int {\n    return prices.length\n}\n", cancellationToken).ConfigureAwait(false);
        string bin = Path.Combine(kit.Folder, "bin");
        foreach (string[] options in new[] { Array.Empty<string>(), ["--json"] })
        {
            ProcessResult refused = await kit.AgniAsync(cancellationToken, ["build", "kmap.agni", "--pack", .. options]).ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("AGNI3627", refused.Output + refused.Error);
            Check.Contains("cannot be imported.", refused.Output + refused.Error);
            Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), string.Join(" ", options) + " writes nothing into bin/");
        }

        await kit.WriteAsync("agni.toml", "name = \"kmap\"\nversion = \"1.0.0\"\nkind = \"library\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int {\n    return n\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult unnamed = await kit.AgniAsync(cancellationToken, "build", "kmap.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, unnamed.ExitCode, unnamed.Output + unnamed.Error);
        Check.Contains("AGNI3631: agni.toml: --pack needs an authors line and a description line.", unnamed.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "a pack without authors writes nothing into bin/");

        await kit.WriteAsync("agni.toml", "name = \"kmap\"\nversion = \"1.0.0\"\nkind = \"library\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("a.agni", "fn minimum() -> Int {\n    return 5\n}\n\n" + Note + " Gives the floor.\npub fn floor(n: Int) -> Int\n    requires n >= minimum()\n    ensures result >= minimum()\n{\n    return minimum()\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("b.agni", Note + " Gives the least.\npub fn minimum() -> Int {\n    return 100\n}\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("kmap.agni", "use a\nuse b\n\n" + Note + " Counts.\npub fn size(n: Int) -> Int {\n    return n\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult rebound = await kit.AgniAsync(cancellationToken, "build", "kmap.agni", "--pack").ConfigureAwait(false);
        Check.Equal(2, rebound.ExitCode, rebound.Output + rebound.Error);
        Check.Contains("a.agni:7:5: error AGNI3627: The promise 'requires n >= minimum()' of 'floor' names 'minimum', which is not pub", rebound.Error);
        Check.Contains("Make 'minimum' pub with a name no other file of the library uses", rebound.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "a promise naming a private function writes nothing into bin/");

        await TestRows.RunAsync("private interface helper cannot be rebound to a public helper", async ct =>
        {
            await kit.WriteAsync("a.agni", "fn minimum() -> Int { return 10 }\npub interface Priced {\n    " + Note
                + " Gives a price.\n    fn price(n: Int) -> Int\n        requires n >= minimum()\n}\n", ct).ConfigureAwait(false);
            await kit.WriteAsync("b.agni", Note + " Gives the least.\npub fn minimum() -> Int { return 0 }\n", ct).ConfigureAwait(false);
            ProcessResult refused = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("AGNI3627: The promise 'requires n >= minimum()' of 'Priced.price'", refused.Error);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("oversized source entry is refused", async ct =>
        {
            await kit.WriteAsync("kmap.agni", Note + new string('x', checked((int)LibraryPackages.LargestEntryBytes))
                + "\n" + Note + " Counts.\npub fn size(n: Int) -> Int { return n }\n", ct).ConfigureAwait(false);
            ProcessResult refused = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("agni/source/kmap.agni is too large", refused.Error);
            Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "oversized source writes nothing into bin/");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("oversized embedded contract is refused", async ct =>
        {
            await kit.WriteAsync("kmap.agni", Note + " " + new string('x', LibraryAssemblies.LargestContractBytes)
                + "\npub fn size(n: Int) -> Int { return n }\n", ct).ConfigureAwait(false);
            ProcessResult refused = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("AGNI3624", refused.Error);
            Check.Contains("the contract resource exceeds the 16 MiB limit", refused.Error);
            Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "oversized contract writes nothing into bin/");
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("oversized archive names the size in MiB", async ct =>
        {
            string archive = Path.Combine(kit.Folder, "oversized.nupkg");
            await using (var file = File.Create(archive))
            {
                file.SetLength(LibraryPackages.LargestPackageBytes + 1);
            }

            ProcessResult refused = await kit.AgniAsync(ct, "contracts", "oversized.nupkg").ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("is larger than 256 MiB.", refused.Error);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("an interrupted publication is rolled back and a concurrent pack is refused", async ct =>
        {
            string state = Path.Combine(kit.Folder, ".agni");
            string staging = Path.Combine(state, "pack-stage");
            Directory.CreateDirectory(staging);
            await File.WriteAllTextAsync(Path.Combine(staging, "stale.dll"), "stale", ct).ConfigureAwait(false);
            string transaction = Path.Combine(bin, ".agni-pack-" + Guid.NewGuid().ToString("N"));
            string outputs = Directory.CreateDirectory(Path.Combine(transaction, "outputs")).FullName;
            string backup = Directory.CreateDirectory(Path.Combine(transaction, "backup")).FullName;
            Directory.CreateDirectory(Path.Combine(transaction, "incoming"));
            Directory.CreateDirectory(Path.Combine(transaction, "backing-up"));
            Directory.CreateDirectory(Path.Combine(transaction, "installing"));
            await File.WriteAllTextAsync(Path.Combine(outputs, "kmap.dll"), Written("partial"), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(outputs, "new-only.dll"), Written("partial"), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(backup, "kmap.dll"), "previous", ct).ConfigureAwait(false);
            string target = Path.Combine(bin, "kmap.dll");
            await File.WriteAllTextAsync(target, "partial", ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(bin, "new-only.dll"), "partial", ct).ConfigureAwait(false);
            await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int\n    ensures result > 0\n{ return 0 }\n", ct).ConfigureAwait(false);
            using (File.Open(Path.Combine(state, "pack.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None))
            {
                ProcessResult busy = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
                Check.Equal(2, busy.ExitCode, busy.Output + busy.Error);
                Check.Contains("pack.lock", busy.Error);
                Check.Equal("partial", await File.ReadAllTextAsync(target, ct).ConfigureAwait(false));
            }

            ProcessResult recovered = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(1, recovered.ExitCode, recovered.Output + recovered.Error);
            Check.Contains("AGNI3630", recovered.Error);
            Check.Equal("previous", await File.ReadAllTextAsync(target, ct).ConfigureAwait(false));
            Check.True(!File.Exists(Path.Combine(bin, "new-only.dll")), "an output with no previous version is removed");
            Check.True(!Directory.Exists(transaction) && !Directory.Exists(staging), "stale publication and staging are removed");
            File.Delete(target);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("pack recovery leaves an output file another program wrote after the interruption", async ct =>
        {
            string transaction = Path.Combine(bin, ".agni-pack-" + Guid.NewGuid().ToString("N"));
            string outputs = Directory.CreateDirectory(Path.Combine(transaction, "outputs")).FullName;
            string backup = Directory.CreateDirectory(Path.Combine(transaction, "backup")).FullName;
            Directory.CreateDirectory(Path.Combine(transaction, "incoming"));
            Directory.CreateDirectory(Path.Combine(transaction, "backing-up"));
            Directory.CreateDirectory(Path.Combine(transaction, "installing"));
            await File.WriteAllTextAsync(Path.Combine(outputs, "kmap.dll"), Written("written by agni"), ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(backup, "kmap.dll"), "previous", ct).ConfigureAwait(false);
            string target = Path.Combine(bin, "kmap.dll");
            await File.WriteAllTextAsync(target, "written by another tool", ct).ConfigureAwait(false);
            await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int { return n }\n", ct).ConfigureAwait(false);
            ProcessResult refused = await kit.AgniAsync(ct, "build", "kmap.agni").ConfigureAwait(false);
            Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            Check.Contains("Another program wrote 'bin/kmap.dll' after the interrupted build, so Agni left it as it is. Move it out of the output folder or delete it, then build again.", refused.Error.Replace('\\', '/'));
            Check.Equal("written by another tool", await File.ReadAllTextAsync(target, ct).ConfigureAwait(false));
            Check.Equal("previous", await File.ReadAllTextAsync(Path.Combine(backup, "kmap.dll"), ct).ConfigureAwait(false));
            File.Delete(target);
            Directory.Delete(transaction, recursive: true);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("a plain build clears leftovers of a killed pack and the next pack succeeds", async ct =>
        {
            string staging = Path.Combine(kit.Folder, ".agni", "pack-stage");
            Directory.CreateDirectory(staging);
            await File.WriteAllTextAsync(Path.Combine(staging, "kmap.dll"), "stale", ct).ConfigureAwait(false);
            string transaction = Path.Combine(bin, ".agni-pack-" + Guid.NewGuid().ToString("N"));
            string outputs = Directory.CreateDirectory(Path.Combine(transaction, "outputs")).FullName;
            string backup = Directory.CreateDirectory(Path.Combine(transaction, "backup")).FullName;
            Directory.CreateDirectory(Path.Combine(transaction, "incoming"));
            Directory.CreateDirectory(Path.Combine(transaction, "backing-up"));
            await File.WriteAllTextAsync(Path.Combine(outputs, "kmap.dll"), "", ct).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(backup, "kmap.dll"), "previous", ct).ConfigureAwait(false);
            string cleanup = Directory.CreateDirectory(Path.Combine(bin, ".agni-pack-cleanup-" + Guid.NewGuid().ToString("N"))).FullName;
            await File.WriteAllTextAsync(Path.Combine(cleanup, "kmap.pdb"), "half removed", ct).ConfigureAwait(false);
            await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int { return n }\n", ct).ConfigureAwait(false);
            ProcessResult plain = await kit.AgniAsync(ct, "build", "kmap.agni").ConfigureAwait(false);
            Check.Equal(0, plain.ExitCode, plain.Output + plain.Error);
            Check.True(!Directory.EnumerateDirectories(bin, ".agni-pack-*").Any() && !Directory.Exists(staging), "the plain build removed the pack leftovers");
            ProcessResult packed = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
            Check.Contains("Packed kmap 1.0.0", packed.Output);
        }, cancellationToken).ConfigureAwait(false);

        await TestRows.RunAsync("publication failure preserves the previous build", async ct =>
        {
            await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int { return n }\n", ct).ConfigureAwait(false);
            ProcessResult first = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
            Check.Equal(0, first.ExitCode, first.Output + first.Error);
            var before = Directory.GetFiles(bin).ToDictionary(static path => path, File.ReadAllBytes, StringComparer.Ordinal);
            await kit.WriteAsync("kmap.agni", Note + " Counts.\npub fn size(n: Int) -> Int { return 0 }\n", ct).ConfigureAwait(false);
            string blocked = Path.Combine(bin, "kmap.1.0.1.nupkg");
            FileStream? held = null;
            if (OperatingSystem.IsWindows())
            {
                held = File.Open(Path.Combine(bin, "kmap.pdb"), FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            else
            {
                Directory.CreateDirectory(blocked);
                string project = await File.ReadAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), ct).ConfigureAwait(false);
                await kit.WriteAsync("agni.toml", project.Replace("1.0.0", "1.0.1", StringComparison.Ordinal), ct).ConfigureAwait(false);
            }

            using (held)
            {
                ProcessResult refused = await kit.AgniAsync(ct, "build", "kmap.agni", "--pack").ConfigureAwait(false);
                Check.Equal(2, refused.ExitCode, refused.Output + refused.Error);
            }

            foreach ((string path, byte[] bytes) in before)
            {
                Check.True(bytes.AsSpan().SequenceEqual(File.ReadAllBytes(path)), Path.GetFileName(path) + " was preserved");
            }

            Check.True(!Directory.EnumerateDirectories(bin, ".agni-pack-*").Any(), "temporary files were removed");
        }, cancellationToken).ConfigureAwait(false);
    }

    private static string Written(string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        return bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " " + Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    private static async Task<CliKit> LibraryAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(name);
        await kit.WriteAsync("agni.toml", Project, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Source, cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static async Task Package_holds_the_library_sources_and_certificates(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-pack", cancellationToken).ConfigureAwait(false);
        ProcessResult first = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, first.ExitCode, "exit code: " + first.Error);
        Check.Contains("Packed shop 1.2.0 into bin/shop.1.2.0.nupkg.", first.Output);
        string packagePath = Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg");
        byte[] bytes = await File.ReadAllBytesAsync(packagePath, cancellationToken).ConfigureAwait(false);

        using (var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
        {
            string[] names = [.. zip.Entries.Select(static e => e.FullName)];
            Check.SameItems(names.Order(StringComparer.Ordinal), names, "entries are sorted");
            Check.True(zip.Entries.All(static e => e.LastWriteTime.Year == 2000), "fixed timestamps");
            Check.True(zip.Entries.All(static e => e.ExternalAttributes == unchecked((int)0x81A40000)), "every entry is an ordinary readable file");
            Check.SameItems(["agni/source/shop.agni", "lib/net11.0/shop.dll", "shop.nuspec"],
                names.Where(static n => !n.StartsWith("agni/certificates/", StringComparison.Ordinal)), "the source, the library and the .nuspec");
            using var nuspecReader = new StreamReader(zip.GetEntry("shop.nuspec")!.Open(), Encoding.UTF8);
            string nuspec = await nuspecReader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            Check.Contains("<id>shop</id>", nuspec);
            Check.Contains("<version>1.2.0</version>", nuspec);
            Check.Contains("<group targetFramework=\"net11.0\">", nuspec);
            Check.Contains("<dependency id=\"Agni.Runtime\" version=\"" + typeof(Agni.Runtime.SourceLocation).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0] + "\" />", nuspec);
            Check.Contains("<dependency id=\"Humanizer\" version=\"2.14.1\" />", nuspec);
            Check.Contains("<authors>Agni tests</authors>", nuspec);
            Check.Contains("<description>A library for the Agni tests.</description>", nuspec);
        }

        foreach (string file in new[] { "bin/shop.1.2.0.nupkg", "bin/shop.dll" })
        {
            ProcessResult sheet = await kit.AgniAsync(cancellationToken, "contracts", file).ConfigureAwait(false);
            Check.Equal(0, sheet.ExitCode, sheet.Output + sheet.Error);
            Check.Contains(file.EndsWith(".nupkg", StringComparison.Ordinal) ? "Package shop 1.2.0: 2 public functions" : "Package shop: 2 public functions", sheet.Output);
            Check.Contains("ensures result >= low and result <= high    Proved", sheet.Output);
            Check.Contains("    " + Note + " Keeps a number inside the range from low to high.", sheet.Output);
            ProcessResult json = await kit.AgniAsync(cancellationToken, "contracts", file, "--json").ConfigureAwait(false);
            Check.Contains("\"status\":\"package\"", json.Output);
            using JsonDocument view = JsonDocument.Parse(json.Output);
            ReadOnlyMemory<byte> stored = file.EndsWith(".nupkg", StringComparison.Ordinal)
                ? LibraryPackages.Read(Path.Combine(kit.Folder, file)).StoredContract
                : LibraryAssemblies.ReadContract(Path.Combine(kit.Folder, file)).StoredContract;
            using JsonDocument resource = JsonDocument.Parse(stored);
            Check.True(JsonElement.DeepEquals(resource.RootElement, view.RootElement.GetProperty("contract")), "JSON uses the parsed artifact's resource");
        }

        LibraryPackageRead read = LibraryPackages.Read(packagePath);
        Check.True(read.IsValid, "the package reads back: " + string.Join("; ", read.Problems));
        LibraryPackage package = read.Package!;
        Check.Equal("shop", package.Id);
        Check.Equal("1.2.0", package.Version);
        Check.SameItems(["shop.agni"], package.Sources.Select(static s => s.Name), "source files");
        Check.Equal(Source, package.Sources[0].Text, "source text");
        Check.True(package.Certificates.Count > 0, "Proved promises carry certificates");
        Check.True(package.Certificates.All(static c => c.Name.StartsWith("clamp-ensures-", StringComparison.Ordinal) || c.Name.StartsWith("next-ensures-", StringComparison.Ordinal)),
            "certificates come only from Proved promises: " + string.Join(", ", package.Certificates.Select(static c => c.Name)));
        Check.True(package.Certificates.Any(static c => c.Name.StartsWith("clamp-ensures-", StringComparison.Ordinal)), "clamp's ensures has certificates");
        Check.True(!package.Certificates.Any(static c => c.Name.Contains("requires", StringComparison.Ordinal)), "the requires with no caller is not Proved and has no certificate");
        foreach (LibraryPackageFile certificate in package.Certificates)
        {
            using JsonDocument goal = JsonDocument.Parse(certificate.Text);
            JsonElement root = goal.RootElement;
            string[] assumptions = [.. root.GetProperty("assumptions").EnumerateArray().Select(static a => a.GetString()!)];
            KernelResult recheck = ProofKernel.Check(root.GetProperty("goal").GetString()!, assumptions, root.GetProperty("certificate").GetString()!);
            Check.True(recheck.IsAccepted, certificate.Name + " is accepted again by the kernel: " + recheck.Reason);
        }

        ProcessResult second = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, second.ExitCode, "second exit code: " + second.Error);
        byte[] again = await File.ReadAllBytesAsync(packagePath, cancellationToken).ConfigureAwait(false);
        Check.True(bytes.AsSpan().SequenceEqual(again), "the same input gives an identical package");

        string[] databaseNames = ["Agni.Sql", "Agni.Sqlite", "Agni.Postgres", "Agni.SqlServer"];
        string bin = Path.Combine(kit.Folder, "bin");
        Check.SameItems([], databaseNames.Where(name => File.Exists(Path.Combine(bin, name + ".dll"))), "plain pack has no database runtime");
        Check.SameItems([], package.Dependencies.Where(dependency => databaseNames.Contains(dependency.Id)), "plain package has no database dependency");
        string requiredRuntime = package.Dependencies.Single(static dependency => dependency.Id == "Agni.Runtime").Version;
        await kit.WriteAsync("agni.toml", Project[..Project.IndexOf("[packages]", StringComparison.Ordinal)], cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", """
            use package "Agni.Sql"

            async fn same(db: sql.Database) -> Result<sql.Database, sql.DbError> { return Ok(db) }

            """ + "\n" + Source, cancellationToken).ConfigureAwait(false);
        ProcessResult withDatabase = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, withDatabase.ExitCode, withDatabase.Output + withDatabase.Error);
        Check.SameItems(["Agni.Sql"], databaseNames.Where(name => File.Exists(Path.Combine(bin, name + ".dll"))), "pack copies the runtimes in use");
        LibraryPackageRead databasePackage = LibraryPackages.Read(packagePath);
        Check.True(databasePackage.IsValid, string.Join(" | ", databasePackage.Problems));
        Check.SameItems([new LibraryPackageDependency("Agni.Sql", "[" + requiredRuntime + "]")],
            databasePackage.Package!.Dependencies.Where(dependency => databaseNames.Contains(dependency.Id)), "exact database dependencies");

        using CliKit buyer = CliKit.Open("split-database-buyer");
        string feed = Directory.CreateDirectory(Path.Combine(buyer.Folder, "feed")).FullName;
        await buyer.WriteAsync("NuGet.Config", """
            <configuration>
              <config><add key="globalPackagesFolder" value="cache" /></config>
              <packageSources><clear /><add key="local" value="feed" /></packageSources>
            </configuration>
            """, cancellationToken).ConfigureAwait(false);
        File.Copy(packagePath, Path.Combine(feed, Path.GetFileName(packagePath)));
        byte[] runtime = await File.ReadAllBytesAsync(typeof(Agni.Runtime.SourceLocation).Assembly.Location, cancellationToken).ConfigureAwait(false);
        foreach ((string id, byte[] dll) in new (string, byte[])[]
        {
            ("Agni.Runtime", runtime), ("Agni.Sql", [0]),
        })
        {
            byte[] archive = LibraryPackages.Write(new LibraryPackageContent(id, requiredRuntime, "net11.0", [], [.. dll], [], []));
            await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName(id, requiredRuntime)), archive, cancellationToken).ConfigureAwait(false);
        }

        const string Buyer = "name = \"buyer\"\n[database]\nkind = \"postgresql\"\n[packages]\nShop = \"1.2.0\"\n";
        await buyer.WriteAsync("agni.toml", Buyer, cancellationToken).ConfigureAwait(false);
        await buyer.WriteAsync("main.agni", """
            use package "Shop"
            use package "Agni.Postgres"

            async fn main() {
                let opened = await postgres.open()
                print("{shop.next(3)}")
            }
            """, cancellationToken).ConfigureAwait(false);
        ProcessResult bought = await buyer.AgniAsync(cancellationToken, "build", "main.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(0, bought.ExitCode, bought.Output + bought.Error);
        string buyerBin = Path.Combine(buyer.Folder, "bin");
        Check.SameItems(["Agni.Sql", "Agni.Postgres"],
            databaseNames.Where(name => File.Exists(Path.Combine(buyerBin, name + ".dll"))), "caller and library providers are copied");
        foreach (string name in new[] { "Agni.Sql", "Agni.Postgres" })
        {
            string file = name + ".dll";
            byte[] copied = await File.ReadAllBytesAsync(Path.Combine(buyerBin, file), cancellationToken).ConfigureAwait(false);
            byte[] bundled = await File.ReadAllBytesAsync(Path.Combine(Path.GetDirectoryName(Agni.Tests.Tooling.Agni.Program)!, "libraries", file), cancellationToken).ConfigureAwait(false);
            Check.True(copied.AsSpan().SequenceEqual(bundled), name + " comes from the compiler");
        }

        const string OldVersion = "0.0.1";
        byte[] oldSqlite = LibraryPackages.Write(new LibraryPackageContent("Agni.Sqlite", OldVersion, "net11.0", [], [0], [], []));
        await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName("Agni.Sqlite", OldVersion)), oldSqlite, cancellationToken).ConfigureAwait(false);
        byte[] oldShop = LibraryPackages.Write(new LibraryPackageContent("OldShop", "1.0.0", "net11.0",
            [new LibraryPackageDependency("Agni.Sqlite", "[" + OldVersion + "]")], [0], [], []));
        await File.WriteAllBytesAsync(Path.Combine(feed, LibraryPackages.FileName("OldShop", "1.0.0")), oldShop, cancellationToken).ConfigureAwait(false);
        await buyer.WriteAsync("agni.toml", "name = \"buyer\"\n[packages]\nOldShop = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await buyer.WriteAsync("main.agni", "use package \"OldShop\"\nfn main() {}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult mismatch = await buyer.AgniAsync(cancellationToken, "build", "main.agni", "--msbuild").ConfigureAwait(false);
        Check.True(mismatch.ExitCode != 0, "an incompatible provider refuses the build");
        Check.Contains("needs a different version of Agni.Sqlite", mismatch.Error);

        byte[] broken = [.. bytes];
        broken[0] = (byte)'X';
        Check.True(LibraryPackages.Read(broken).Problems.Single().StartsWith("AGNI3626: ", StringComparison.Ordinal), "a damaged package is refused");
    }

    private static async Task Contract_reads_back_from_the_built_library(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-contract", cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "exit code: " + built.Error);
        string dll = Path.Combine(kit.Folder, "bin", "shop.dll");
        LibraryContractRead read = LibraryAssemblies.ReadContract(dll);
        Check.True(read.IsValid, "the contract reads back: " + string.Join("; ", read.Problems));
        LibraryContract contract = read.Contract!;
        Check.Equal("shop", contract.Library);
        Check.SameItems(["clamp", "next"], contract.Functions.Select(static f => f.Name), "pub functions");
        Check.SameItems(["requires low <= high Guarded", "ensures result >= low and result <= high Proved"],
            contract.Functions[0].Promises.Select(static p => p.Text + " " + Verdicts.Name(p.Verdict)), "verdicts from verify");

        byte[] image = await File.ReadAllBytesAsync(dll, cancellationToken).ConfigureAwait(false);
        var context = new AssemblyLoadContext("l2-contract", isCollectible: true);
        try
        {
            Assembly assembly = context.LoadFromStream(new MemoryStream(image));
            Check.Equal("shop", assembly.GetName().Name);
            Check.True(assembly.GetType("Shop.shop") is not null, "the class sits in the project namespace");
            using Stream resource = assembly.GetManifestResourceStream(LibraryAssemblies.ContractResourceName)!;
            using var copy = new MemoryStream();
            await resource.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
            Check.Equal(Encoding.UTF8.GetString(LibraryContracts.Write(contract)), Encoding.UTF8.GetString(copy.ToArray()), ".NET sees the same embedded contract");
        }
        finally
        {
            context.Unload();
        }

        byte[] newer = [.. image];
        byte[] marker = Encoding.UTF8.GetBytes("\"formatVersion\": 1");
        int at = newer.AsSpan().IndexOf(marker);
        newer[at + marker.Length - 1] = (byte)'9';
        Check.True(LibraryAssemblies.ReadContract(newer).Problems.Single().StartsWith("AGNI3625: The library contract uses format version 9", StringComparison.Ordinal), "a newer contract is refused");
        Check.True(LibraryAssemblies.ReadContract(new byte[] { 1, 2, 3 }).Problems.Single().StartsWith("AGNI3624: ", StringComparison.Ordinal), "an unreadable file is refused");
        string runtime = Path.Combine(kit.Folder, "bin", "Agni.Runtime.dll");
        Check.True(LibraryAssemblies.ReadContract(runtime).Problems.Single().StartsWith("AGNI3623: ", StringComparison.Ordinal), "a library without a contract is refused");
        using var pe = new PEReader(new MemoryStream(image));
        Check.SameItems([LibraryAssemblies.ContractResourceName],
            pe.GetMetadataReader().ManifestResources.Select(h => pe.GetMetadataReader().GetString(pe.GetMetadataReader().GetManifestResource(h).Name)), "one embedded resource");
    }

    private static async Task Broken_promise_refuses_the_library_build(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l7-broken", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("shop.agni", Source.Replace("    return n + 1\n", "    return n\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        string bin = Path.Combine(kit.Folder, "bin");
        foreach (string[] options in new[] { Array.Empty<string>(), ["--pack"], ["--json"], ["--pack", "--json"] })
        {
            ProcessResult refused = await kit.AgniAsync(cancellationToken, ["build", "shop.agni", .. options]).ConfigureAwait(false);
            string shown = string.Join(" ", options);
            Check.Equal(1, refused.ExitCode, shown + " exit code: " + refused.Output + refused.Error);
            Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), shown + " writes nothing into bin/");
            string said = refused.Error;
            if (options.Contains("--json"))
            {
                using JsonDocument doc = JsonDocument.Parse(refused.Output);
                Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), shown + " status");
                said = string.Join("\n", doc.RootElement.GetProperty("diagnostics").EnumerateArray()
                    .Select(static d => d.GetProperty("code").GetString() + ": " + d.GetProperty("message").GetString()));
            }

            Check.Contains("AGNI3630", said);
            Check.Contains("in next, the promise 'ensures result > n' is Broken, for example by next with n = ", said);
            Check.True(!said.Contains("clamp", StringComparison.Ordinal), shown + " names only the Broken promise: " + said);
        }

        ProcessResult msbuild = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--msbuild").ConfigureAwait(false);
        Check.Equal(1, msbuild.ExitCode, "MSBuild exit code: " + msbuild.Error);
        Check.Contains("shop.agni(18,5): error AGNI3630: ", msbuild.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "MSBuild mode writes nothing into bin/");

        await kit.WriteAsync("shop.agni", Note + " Doubles a number.\npub fn twice(n: Int) -> Int {\n    return n * 2\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult overflow = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(1, overflow.ExitCode, "a Broken overflow check refuses the library: " + overflow.Output + overflow.Error);
        Check.Contains("shop.agni:3:14: error AGNI3630: The library is not built: in twice, the arithmetic check '*' at line 3, column 14 cannot overflow is Broken, for example by twice with n = ", overflow.Error);
        Check.True(!Directory.Exists(bin) || !Directory.EnumerateFileSystemEntries(bin).Any(), "a Broken overflow check writes nothing into bin/");

        await kit.WriteAsync("shop.agni", Note + " Keeps a number.\npub fn keep(n: Int) -> Int\n    ensures result > 5\n    ensures result > 0\n{\n    return n\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult lines = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, lines.ExitCode, "two Broken promise lines refuse the library: " + lines.Output + lines.Error);
        Check.Equal(2, lines.Error.Split("error AGNI3630").Length - 1, "one AGNI3630 for each Broken line, also the line that leans on the first: " + lines.Error);
        Check.Contains("in keep, the promise 'ensures result > 0' is Broken, for example by keep with n = ", lines.Error);

        await kit.WriteAsync("shop.agni", Note + " Gives a start value.\npub fn start() -> Int\n    ensures result > 0\n{\n    var n = 0\n    for i in 0..3 {\n        n = n + i\n    }\n    return n - 3\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult start = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, start.ExitCode, "a Broken function with no parameters refuses the library: " + start.Output + start.Error);
        Check.Contains("error AGNI3630: The library is not built: in start, the promise 'ensures result > 0' is Broken", start.Error);

        await kit.WriteAsync("shop.agni", Source, cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "a library whose requires is not proved still builds: " + built.Error);
        Check.True(File.Exists(Path.Combine(bin, "shop.1.2.0.nupkg")), "the package is written once nothing is Broken");
    }

    private static async Task The_web_library_is_used_as_web(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("web-name");
        await LibraryCallerTests.PrepareAsync(kit, "1.0.0", Note + " Gives the number back.\npub fn same(n: Int) -> Int { return n }\n", cancellationToken).ConfigureAwait(false);
        const string about = "version = \"1.0.0\"\nauthors = \"Agni tests\"\ndescription = \"A library for the Agni tests.\"\nkind = \"library\"\n";
        await kit.WriteAsync("agni.toml", "name = \"Agni.Web\"\n" + about, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("web.agni", Note + " Holds a status.\npub record Page { status: Int }\n"
            + Note + " Makes a page.\npub fn page(status: Int) -> Page\n    ensures result.status == status\n{ return Page(status: status) }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult packed = await kit.AgniAsync(cancellationToken, "build", "web.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, packed.ExitCode, packed.Output + packed.Error);
        Check.True(File.Exists(Path.Combine(kit.Folder, "bin", "Agni.Web.dll")), "the library DLL has the full name");
        string archive = Path.Combine(kit.Folder, "bin", LibraryPackages.FileName("Agni.Web", "1.0.0"));
        File.Move(archive, Path.Combine(kit.Folder, "feed", Path.GetFileName(archive)));
        File.Delete(Path.Combine(kit.Folder, "web.agni"));

        await kit.WriteAsync("agni.toml", "name = \"middle\"\n" + about + "\n[packages]\nAgni.Web = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("middle.agni", "use package \"Agni.Web\"\n" + Note + " Makes a good page.\npub fn good() -> web.Page { return web.page(200) }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult middle = await kit.AgniAsync(cancellationToken, "build", "middle.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, middle.ExitCode, middle.Output + middle.Error);
        archive = Path.Combine(kit.Folder, "bin", LibraryPackages.FileName("middle", "1.0.0"));
        File.Move(archive, Path.Combine(kit.Folder, "feed", Path.GetFileName(archive)));
        File.Delete(Path.Combine(kit.Folder, "middle.agni"));

        await kit.WriteAsync("agni.toml", "name = \"buyer\"\n\n[packages]\nAgni.Web = \"1.0.0\"\nmiddle = \"1.0.0\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", "use package \"Agni.Web\"\nuse package \"middle\"\nfn status(page: web.Page) -> Int { return page.status }\nfn main() { print(\"{status(web.page(404))} {status(middle.good())}\") }\n", cancellationToken).ConfigureAwait(false);
        ProcessResult run = await kit.AgniAsync(cancellationToken, "run", "main.agni").ConfigureAwait(false);
        Check.Equal((0, "404 200"), (run.ExitCode, run.Output.Trim()), run.Error);
        ProcessResult contracts = await kit.AgniAsync(cancellationToken, "contracts", "main.agni").ConfigureAwait(false);
        Check.Contains("Agni.Web 1.0.0, page, ensures result.status == status (Proved)", contracts.Output);
    }

    private static async Task Library_without_main_builds(CancellationToken cancellationToken)
    {
        using CliKit kit = await LibraryAsync("l2-nomain", cancellationToken).ConfigureAwait(false);
        ProcessResult built = await kit.AgniAsync(cancellationToken, "build", "shop.agni", "--json").ConfigureAwait(false);
        Check.Equal(0, built.ExitCode, "exit code: " + built.Output + built.Error);
        using JsonDocument doc = JsonDocument.Parse(built.Output);
        Check.Equal("built", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal("library", doc.RootElement.GetProperty("kind").GetString(), "kind");
        Check.True(File.Exists(Path.Combine(kit.Folder, "bin", "shop.dll")), "bin/shop.dll is written");
        Check.True(!File.Exists(Path.Combine(kit.Folder, "bin", "shop.1.2.0.nupkg")), "no package without --pack");
        using var pe = new PEReader(File.OpenRead(Path.Combine(kit.Folder, "bin", "shop.dll")));
        Check.True(!pe.PEHeaders.IsExe, "a library has no entry point");

        await kit.WriteAsync("agni.toml", "name = \"shop\"\n", cancellationToken).ConfigureAwait(false);
        ProcessResult program = await kit.AgniAsync(cancellationToken, "build", "shop.agni").ConfigureAwait(false);
        Check.Equal(1, program.ExitCode, "a program project still needs main");
        Check.Contains("has no main, so there is no program to build", program.Error);
    }

    private static async Task Same_sources_in_two_folders_give_identical_packages(CancellationToken cancellationToken)
    {
        using CliKit first = await LibraryAsync("l8-here", cancellationToken).ConfigureAwait(false);
        using CliKit second = await LibraryAsync("l8-somewhere-else-deeper", cancellationToken).ConfigureAwait(false);

        ProcessResult one = await first.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, one.ExitCode, "first exit code: " + one.Error);
        ProcessResult two = await second.AgniAsync(cancellationToken, "build", "shop.agni", "--pack").ConfigureAwait(false);
        Check.Equal(0, two.ExitCode, "second exit code: " + two.Error);
        foreach (string file in new[] { "shop.dll", "shop.pdb", "shop.1.2.0.nupkg" })
        {
            byte[] here = await File.ReadAllBytesAsync(Path.Combine(first.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            byte[] there = await File.ReadAllBytesAsync(Path.Combine(second.Folder, "bin", file), cancellationToken).ConfigureAwait(false);
            Check.True(here.AsSpan().SequenceEqual(there), file + " is byte-identical in both folders");
        }
    }
}
