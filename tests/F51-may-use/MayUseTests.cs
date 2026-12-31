using System.Text.Json;
using Agni.Metadata;
using Agni.Metadata.MayUse;
using Agni.TestRunner;
using Agni.Tests.Foreign;
using Agni.Tests.Libraries;
using Agni.Tests.Tooling;

namespace Agni.Tests.MayUse;

internal static class MayUseTests
{
    private static readonly string Intent = new('/', 2);

    private static readonly string Main = """
        use prices

        INTENT The total for a number of items.
        fn total(count: Int) -> Int
            requires count >= 0 and count <= 1000
            ensures result >= 0
        {
            return count * 100
        }

        fn main() {
            print("{total(3)} {prices.price(2)}")
        }

        """.Replace("INTENT", Intent, StringComparison.Ordinal);

    private static readonly string Prices = """
        INTENT The price in cents.
        pub fn price(item: Int) -> Int {
            return item * 100
        }

        """.Replace("INTENT", Intent, StringComparison.Ordinal);

    private const string Files = """
        foreign "System.IO.File" {
            fn Delete(path: Text)
        }

        """;

    private const string Web = """
        foreign "System.Net.Http.HttpClient" {
            type Client
            fn new() -> Client
        }

        """;

    [Test]
    private static async Task The_table_covers_every_public_part_of_dotnet(CancellationToken cancellationToken)
    {
        ReferenceSet references = await ReferencePack.OpenAsync(cancellationToken).ConfigureAwait(false);
        TypeKey[] types = [.. references.Libraries.SelectMany(static library => library.PublicTypes.Keys)];
        Check.Equal(string.Empty, string.Join(' ', types.Select(static type => type.Namespace).Distinct().Where(static space => !PowerTable.KnowsNamespace(space)).Order(StringComparer.Ordinal)), "namespaces without a word");
        HashSet<string> known = [.. types.Select(static type => type.Namespace + "." + type.Name.Split('+', '`')[0])];
        Check.Equal(string.Empty, string.Join(' ', PowerTable.NamedTypes.Where(name => !known.Contains(name))), "types in the table that .NET does not have");
    }

    [Test]
    private static Task Each_part_gets_its_word(CancellationToken cancellationToken)
    {
        foreach ((string space, string type, string member, bool text, Powers? expected) in ((string, string, string, bool, Powers?)[])
        [
            ("System", "Math", "Max", false, Powers.Nothing),
            ("System.IO", "File", "Delete", true, Powers.Files),
            ("System.IO", "StreamReader", ".ctor", true, Powers.Files),
            ("System.IO", "StreamReader", ".ctor", false, Powers.Nothing),
            ("System.IO", "FileNotFoundException", ".ctor", true, Powers.Nothing),
            ("System.Net.Http", "HttpClient", "GetAsync", true, Powers.Internet),
            ("System.Net.Http", "StringContent", ".ctor", true, Powers.Nothing),
            ("System.Diagnostics", "Process", "Start", true, Powers.OtherPrograms),
            ("System.Diagnostics", "Stopwatch", "Start", false, Powers.Nothing),
            ("System", "Environment", "GetEnvironmentVariable", true, Powers.ComputerSettings),
            ("System", "Environment", "get_NewLine", false, Powers.Nothing),
            ("System.Reflection", "MethodBase", "Invoke", false, Powers.Anything),
            ("System.Linq.Expressions", "Expression`1", "Compile", false, Powers.Anything),
            ("System.Xml", "XmlReader", "Create", true, Powers.Files | Powers.Internet),
            ("System.Collections.Generic", "List`1+Enumerator", "MoveNext", false, Powers.Nothing),
            ("Some.Other", "Thing", "Run", false, null),
        ])
        {
            Check.Equal(expected, PowerTable.Find(space, type, member, text), $"{space}.{type}.{member}, text {text}");
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_helper_file_cannot_gain_a_power_unnoticed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f51-helper");
        await kit.WriteAsync("main.agni", Main, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("prices.agni", Prices, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, ["may use: nothing outside itself."], cancellationToken, "contracts", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);

        string deletes = Files + Deleting(Prices);
        await kit.WriteAsync("prices.agni", deletes, cancellationToken).ConfigureAwait(false);
        const string Refused = "AGNI3050: This program can use more than a person approved: prices.agni: files (System.IO.File.Delete).";
        foreach (string command in new[] { "check", "build", "run", "audit" })
        {
            await RunAsync(kit, 1, [Refused], cancellationToken, command, "main.agni").ConfigureAwait(false);
        }

        await RunAsync(kit, 0, ["prices.agni may now use files (System.IO.File.Delete)"], cancellationToken, "contracts", "main.agni", "--diff").ConfigureAwait(false);
        await RunAsync(kit, 0, ["prices.agni may now use files (System.IO.File.Delete)"], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors"], cancellationToken, "check", "main.agni").ConfigureAwait(false);

        await kit.WriteAsync("prices.agni", Web + deletes, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 1, ["prices.agni: internet (new System.Net.Http.HttpClient)"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
        await kit.WriteAsync("prices.agni", Prices, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 0, ["prices.agni may no longer use files"], cancellationToken, "contracts", "main.agni", "--diff").ConfigureAwait(false);
    }

    [Test]
    private static async Task An_older_approval_has_no_list(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f51-older");
        await kit.WriteAsync("main.agni", Main, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("prices.agni", Files + Prices, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
        string path = Path.Combine(kit.Folder, "main.baseline.json");
        System.Text.Json.Nodes.JsonNode approved = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false))!;
        approved.AsObject().Remove("mayUse");
        await kit.WriteAsync("main.baseline.json", approved.ToJsonString(), cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 1, ["AGNI3050", "prices.agni: files"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
        await kit.WriteAsync("prices.agni", Prices, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors"], cancellationToken, "check", "main.agni").ConfigureAwait(false);

        approved["mayUse"] = "files";
        await kit.WriteAsync("main.baseline.json", approved.ToJsonString(), cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 1, ["AGNI3046", "its \"mayUse\" is not a list"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
    }

    [Test]
    private static async Task A_new_version_of_a_package_cannot_gain_a_power_unnoticed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f51-package");
        string rate = Intent + " The price in cents.\npub fn price(item: Int) -> Int {\n    return item\n}\n";
        await LibraryCallerTests.PrepareAsync(kit, "1.0.0", rate, cancellationToken).ConfigureAwait(false);
        await LibraryCallerTests.PrepareAsync(kit, "1.1.0", Files + Deleting(rate), cancellationToken).ConfigureAwait(false);
        const string Project = "name = \"app\"\nversion = \"1.0.0\"\n\n[packages]\nShop = \"1.0.0\"\n";
        await kit.WriteAsync("agni.toml", Project, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Main.Replace("use prices", "use package \"Shop\"", StringComparison.Ordinal).Replace("prices.price", "shop.price", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, ["nothing outside itself"], cancellationToken, "contracts", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors"], cancellationToken, "check", "main.agni").ConfigureAwait(false);

        await kit.WriteAsync("agni.toml", Project.Replace("\"1.0.0\"\n", "\"1.1.0\"\n", StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 1, ["AGNI3050", "shop 1.1.0: files (System.IO.File.Delete)"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
        ProcessResult listed = await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--json").ConfigureAwait(false);
        using JsonDocument sheet = JsonDocument.Parse(listed.Output);
        JsonElement package = sheet.RootElement.GetProperty("mayUse").EnumerateArray().Last();
        Check.Equal("1.1.0", package.GetProperty("version").GetString());
        Check.Equal(false, package.GetProperty("atLeast").GetBoolean(), "an Agni package is listed exactly");
        Check.Equal("files", package.GetProperty("words")[0].GetProperty("word").GetString());
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors"], cancellationToken, "check", "main.agni").ConfigureAwait(false);
    }

    [Test]
    private static async Task A_package_file_is_read_without_trusting_it(CancellationToken cancellationToken)
    {
        byte[] library = await File.ReadAllBytesAsync(typeof(Agni.Cli.ExitCodes).Assembly.Location, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<(Powers Power, string Part)> found = PowerReader.Read(library, new HashSet<string>());
        Check.True(found.Contains((Powers.OtherPrograms, "System.Diagnostics.Process.Start")), "the compiler starts programs");
        Check.True(found.Contains((Powers.Files, "System.IO.File.Delete")), "the compiler deletes files");
        Check.True(found.Any(static item => item.Power == Powers.Anything && item.Part.StartsWith("Agni.", StringComparison.Ordinal)), "an unknown library counts as anything");
        foreach (byte[] damaged in (byte[][])[[], [1, 2, 3], library[..(library.Length / 2)]])
        {
            Check.True(PowerReader.Read(damaged, new HashSet<string>()).Any(static item => item.Power == Powers.Anything), "a damaged file counts as anything");
        }
    }

    [Test]
    private static async Task Required_approvals_cover_what_a_program_may_use(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f51-required");
        const string Plain = "use prices\n\nfn main() {\n    print(\"{prices.price(2)}\")\n}\n";
        await kit.WriteAsync("agni.toml", "name = \"shop\"\napprovals = \"required\"\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("main.agni", Plain, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("prices.agni", Prices, cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors."], cancellationToken, "check", "main.agni").ConfigureAwait(false);

        await kit.WriteAsync("prices.agni", Files + Deleting(Prices), cancellationToken).ConfigureAwait(false);
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "prices.agni", "--approve").ConfigureAwait(false);
        const string Missing = "AGNI3050: main.agni has no approval that covers what the program may use (prices.agni: files (System.IO.File.Delete))";
        await RunAsync(kit, 0, ["warning " + Missing], cancellationToken, "check", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 1, ["error " + Missing], cancellationToken, "build", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 1, ["error " + Missing], cancellationToken, "audit", "main.agni").ConfigureAwait(false);
        await RunAsync(kit, 0, [], cancellationToken, "contracts", "main.agni", "--approve").ConfigureAwait(false);
        await RunAsync(kit, 0, ["no errors."], cancellationToken, "check", "main.agni").ConfigureAwait(false);
    }

    private static string Deleting(string source) =>
        source.Replace("    return", "    Delete(\"orders.txt\")\n    return", StringComparison.Ordinal);

    private static async Task<ProcessResult> RunAsync(CliKit kit, int expected, string[] said, CancellationToken cancellationToken, params string[] arguments)
    {
        ProcessResult result = await kit.AgniAsync(cancellationToken, arguments).ConfigureAwait(false);
        string all = result.Output + result.Error;
        Check.Equal(expected, result.ExitCode, string.Join(' ', arguments) + ": " + all);
        foreach (string part in said)
        {
            Check.Contains(part, all);
        }

        return result;
    }
}
