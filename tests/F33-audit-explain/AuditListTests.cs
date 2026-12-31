using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.AuditExplain;

internal static class AuditListTests
{
    private const string Mix = "audit-mix.agni";

    private const string MixBaseline = "audit-mix.baseline.json";

    private const string ShoutPromise = "ensures result.length >= text.length";

    private const string Stop = "Agni stopped the program: shout broke its promise ensures result.length >= text.length at audit-mix.agni:8:5";

    private const string Plain = "fn main() {\n    print(\"tea\")\n}\n";

    private const string Broken = "fn main() {\n    print(missing)\n}\n";

    private static readonly string[] TrustList =
    [
        "the .NET runtime and its compiler",
        "the trusted promises of the standard library (named properties)",
        "texts of at most 2,147,483,647 characters",
        "decimals computed by IEEE 754 in .NET",
        "the kernel itself",
    ];

    [Test]
    private static async Task Audit_lists_bindings_holes_lower_promises_relied_on_promises_and_agni_s_own_trust(CancellationToken cancellationToken)
    {
        using CliKit kit = await MixAsync("f33-lists", cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "nothing waits: " + audit.Error);
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("bindings", Shows(audit.Output,
                ".NET bindings: 1\n"
                + "  System.String.Concat: fn Concat(first: Text, second: Text) -> Text (line 2, column 5)\n"
                + "      trusted nullability: result is never null\n")),
            ("holes", Shows(audit.Output, "Proof holes: 1\n  double_is_sum: ?? at line 21, column 5 (goal: n * 2 == n + n)\n")),
            ("relied-on unproved promises", Shows(audit.Output,
                "Relied-on unproved promises: 1\n  loud calls shout (line 14, column 12): " + ShoutPromise + " (Guarded)\n")),
            ("agni's own trust list", Shows(audit.Output, "Trusted by Agni:\n" + string.Concat(TrustList.Select(static t => "  " + t + "\n")).TrimEnd('\n'))),
            ("accepted below proved", Accepted_lower_promises_are_listed_with_their_verdict),
            ("nothing to list", Empty_lists_say_none),
            ("a promise that calls a helper", Relied_on_promises_behind_a_helper_are_listed),
        ];
        await RunRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Audit_json_holds_each_list_and_keeps_flags_and_approvals(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("lists without a baseline", Json_lists_without_a_baseline),
            ("accepted below proved and approvals", Json_accepted_lower_and_approvals),
            ("waiting flags unchanged", Json_waiting_flags_keep_their_shape),
        ];
        await RunRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static async Task Audit_exit_codes_stay_one_only_while_a_flag_waits(CancellationToken cancellationToken)
    {
        (string Label, Func<CancellationToken, Task> CheckCase)[] rows =
        [
            ("lists alone give 0", Lists_alone_give_zero),
            ("a waiting flag gives 1", A_waiting_flag_gives_one),
            ("an unusable baseline gives 1", An_unusable_baseline_gives_one),
            ("a file with errors gives 1 and keeps the flags", A_file_with_errors_gives_one_and_keeps_the_flags),
        ];
        await RunRowsAsync(rows, cancellationToken).ConfigureAwait(false);
    }

    private static async Task Accepted_lower_promises_are_listed_with_their_verdict(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-lower", cancellationToken).ConfigureAwait(false);
        ProcessResult before = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Has(before.Output, "Promises accepted below Proved: 1\n  shout: " + ShoutPromise + " (Guarded)\n");
        Has(before.Output, "Taken on trust: 2.\n");
        await EditBaselineAsync(kit, AcceptLower, cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "nothing waits: " + audit.Error);
        Has(audit.Output, "Promises accepted below Proved: 1\n  shout: " + ShoutPromise + " (Guarded)\n");
        Has(audit.Output, "Taken on trust: 3.\n");
    }

    private static async Task Relied_on_promises_behind_a_helper_are_listed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-helper");
        await kit.WriteAsync("shop.agni",
            "fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\n"
            + "fn withdraw(balance: Int, amount: Int) -> Int\n    requires positive(amount)\n    requires amount <= balance\n    ensures result >= 0\n{\n    return balance - amount\n}\n\n"
            + "fn main() {\n    print(\"{withdraw(5, 0)}\")\n}\n",
            cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", "shop.agni").ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "nothing waits: " + audit.Error);
        Has(audit.Output, "Relied-on unproved promises: 1\n  main calls withdraw (line 14, column 13): requires positive(amount) (Guarded)\n");
    }

    private static async Task Empty_lists_say_none(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f33-none");
        await kit.WriteAsync("plain.agni", Plain, cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", "plain.agni").ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "nothing waits");
        Check.Equal(
            "plain.agni has no baseline (plain.baseline.json), so nothing is approved yet and no promise waits for re-review.\n"
            + ".NET bindings: none\n"
            + "This program may use: nothing outside itself.\n"
            + "Proof holes: none\n"
            + "Promises accepted below Proved: none\n"
            + "Relied-on unproved promises: none\n"
            + "Taken on trust: 0.\n"
            + "Trusted by Agni:\n"
            + string.Concat(TrustList.Select(static t => "  " + t + "\n")),
            audit.Output.ReplaceLineEndings("\n"),
            "the whole audit");
    }

    private static async Task Json_lists_without_a_baseline(CancellationToken cancellationToken)
    {
        using CliKit kit = await MixAsync("f33-json", cancellationToken).ConfigureAwait(false);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "audit", Mix, "--json").ConfigureAwait(false);
        Check.Equal(0, json.ExitCode, "json exit code");
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("no-baseline", root.GetProperty("status").GetString(), "status");
        JsonElement binding = root.GetProperty("foreign")[0];
        Check.Equal("System.String", binding.GetProperty("type").GetString(), "binding type");
        Check.Equal("Concat", binding.GetProperty("method").GetString(), "binding method");
        Check.Equal("fn Concat(first: Text, second: Text) -> Text", binding.GetProperty("header").GetString(), "binding header");
        Check.Equal("result is never null", binding.GetProperty("nullability")[0].GetString(), "nullability fact");
        Check.Equal(2, binding.GetProperty("line").GetInt32(), "binding line");
        JsonElement hole = root.GetProperty("holes")[0];
        Check.Equal("double_is_sum", hole.GetProperty("function").GetString(), "hole function");
        Check.Equal(21, hole.GetProperty("line").GetInt32(), "hole line");
        Check.Equal(5, hole.GetProperty("column").GetInt32(), "hole column");
        Check.Equal("n * 2 == n + n", hole.GetProperty("goal")[0].GetString(), "hole goal");
        Check.Equal(0, root.GetProperty("acceptedLower").GetArrayLength(), "nothing approved, so nothing accepted lower");
        JsonElement relied = root.GetProperty("reliedOn")[0];
        Check.Equal("loud", relied.GetProperty("caller").GetString(), "caller");
        Check.Equal("shout", relied.GetProperty("callee").GetString(), "callee");
        Check.Equal(ShoutPromise, relied.GetProperty("promise").GetString(), "relied promise");
        Check.Equal("Guarded", relied.GetProperty("verdict").GetString(), "relied verdict");
        Check.Equal(14, relied.GetProperty("line").GetInt32(), "call line");
        Check.SameItems(TrustList, root.GetProperty("agniTrusts").EnumerateArray().Select(static e => e.GetString() ?? string.Empty), "trust list");
        Check.Equal(0, root.GetProperty("reReview").GetArrayLength(), "no flags");
    }

    private static async Task Json_accepted_lower_and_approvals(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-json-lower", cancellationToken).ConfigureAwait(false);
        await EditBaselineAsync(kit, root =>
        {
            AcceptLower(root);
            root["important"] = new JsonArray(JsonValue.Create("loud"));
            root["approvals"] = new JsonObject { ["loud"] = new JsonArray(JsonValue.Create("asha"), JsonValue.Create("ben")) };
        }, cancellationToken).ConfigureAwait(false);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "audit", Mix, "--json").ConfigureAwait(false);
        Check.Equal(0, json.ExitCode, "json exit code: " + json.Output);
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("clear", root.GetProperty("status").GetString(), "status");
        JsonElement lower = root.GetProperty("acceptedLower")[0];
        Check.Equal("shout", lower.GetProperty("function").GetString(), "function");
        Check.Equal("ensures", lower.GetProperty("kind").GetString(), "kind");
        Check.Equal(ShoutPromise, lower.GetProperty("promise").GetString(), "promise");
        Check.Equal("Guarded", lower.GetProperty("verdict").GetString(), "verdict");
        Check.SameItems(["asha", "ben"], root.GetProperty("approvals").GetProperty("loud").EnumerateArray().Select(static e => e.GetString() ?? string.Empty), "approvals");
    }

    private static async Task Json_waiting_flags_keep_their_shape(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-json-flag", cancellationToken).ConfigureAwait(false);
        await EditBaselineAsync(kit, AddFlag, cancellationToken).ConfigureAwait(false);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "audit", Mix, "--json").ConfigureAwait(false);
        Check.Equal(1, json.ExitCode, "a flag waits");
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        JsonElement root = doc.RootElement;
        Check.Equal("waiting", root.GetProperty("status").GetString(), "status");
        JsonElement flag = root.GetProperty("reReview")[0];
        Check.Equal("shout", flag.GetProperty("function").GetString(), "flag function");
        Check.Equal(ShoutPromise, flag.GetProperty("promise").GetString(), "flag promise");
        Check.Equal(Stop, flag.GetProperty("stop").GetString(), "flag stop");
        Check.Equal(1, root.GetProperty("foreign").GetArrayLength(), "lists are still given");
    }

    private static async Task Lists_alone_give_zero(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-exit-clear", cancellationToken).ConfigureAwait(false);
        await EditBaselineAsync(kit, AcceptLower, cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Check.Equal(0, audit.ExitCode, "bindings, holes and lower promises do not wait: " + audit.Error);
        Check.True(audit.Output.StartsWith("No promise of audit-mix.agni waits for re-review.\n.NET bindings: 1\n", StringComparison.Ordinal), "clear: " + audit.Output);
    }

    private static async Task A_waiting_flag_gives_one(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-exit-flag", cancellationToken).ConfigureAwait(false);
        await EditBaselineAsync(kit, AddFlag, cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, "a flag waits");
        Check.True(
            audit.Output.StartsWith(
                "Waiting for re-review in audit-mix.baseline.json: 1 promise\n"
                + "  shout: " + ShoutPromise + "\n"
                + "      after: " + Stop + "\n"
                + "      clear: agni contracts audit-mix.agni --clear shout\n"
                + "A person reviews each promise, then clears the flags with 'agni contracts audit-mix.agni --clear <function>'.\n"
                + ".NET bindings: 1\n",
                StringComparison.Ordinal),
            "the flag, then the lists: " + audit.Output);
    }

    private static async Task An_unusable_baseline_gives_one(CancellationToken cancellationToken)
    {
        using CliKit kit = await MixAsync("f33-exit-broken", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(MixBaseline, "{ \"reReview\": 3 }", cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix, "--json").ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, "broken baseline");
        using JsonDocument doc = JsonDocument.Parse(audit.Output);
        Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.True(!doc.RootElement.TryGetProperty("foreign", out _), "no lists from a baseline that cannot be used");
    }

    private static async Task A_file_with_errors_gives_one_and_keeps_the_flags(CancellationToken cancellationToken)
    {
        using CliKit kit = await ApprovedMixAsync("f33-exit-errors", cancellationToken).ConfigureAwait(false);
        await EditBaselineAsync(kit, AddFlag, cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Mix, Broken, cancellationToken).ConfigureAwait(false);
        ProcessResult audit = await kit.AgniAsync(cancellationToken, "audit", Mix).ConfigureAwait(false);
        Check.Equal(1, audit.ExitCode, "errors");
        Check.True(audit.Output.StartsWith("Waiting for re-review in audit-mix.baseline.json: 1 promise\n", StringComparison.Ordinal), "flags still shown: " + audit.Output);
        Check.Contains("The lists of .NET bindings, proof holes and trusted promises need audit-mix.agni to check without errors.", audit.Error);
        ProcessResult json = await kit.AgniAsync(cancellationToken, "audit", Mix, "--json").ConfigureAwait(false);
        Check.Equal(1, json.ExitCode, "json errors");
        using JsonDocument doc = JsonDocument.Parse(json.Output);
        Check.Equal("errors", doc.RootElement.GetProperty("status").GetString(), "status");
        Check.Equal(1, doc.RootElement.GetProperty("reReview").GetArrayLength(), "flags kept");
        Check.True(doc.RootElement.GetProperty("diagnostics").GetArrayLength() > 0, "the errors are given");
        Check.True(!doc.RootElement.TryGetProperty("foreign", out _), "no lists from a file with errors");
    }

    private static void Has(string output, string part) => Check.Contains(part, output.ReplaceLineEndings("\n"));

    private static Func<CancellationToken, Task> Shows(string output, string part) => _ =>
    {
        Has(output, part);
        return Task.CompletedTask;
    };

    private static async Task RunRowsAsync((string Label, Func<CancellationToken, Task> CheckCase)[] rows, CancellationToken cancellationToken)
    {
        foreach (var (label, checkCase) in rows)
        {
            try
            {
                await checkCase(cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException failure)
            {
                throw new CheckFailedException($"{label}: {failure.Message}", failure);
            }
        }
    }

    private static async Task<CliKit> MixAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(name);
        string text = await File.ReadAllTextAsync(Path.Combine(Repo.Root, "tests", "F33-audit-explain", "Samples", Mix), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Mix, text, cancellationToken).ConfigureAwait(false);
        return kit;
    }

    private static async Task<CliKit> ApprovedMixAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = await MixAsync(name, cancellationToken).ConfigureAwait(false);
        ProcessResult approve = await kit.AgniAsync(cancellationToken, "contracts", Mix, "--approve").ConfigureAwait(false);
        Check.Equal(0, approve.ExitCode, "approved: " + approve.Error);
        return kit;
    }

    private static async Task EditBaselineAsync(CliKit kit, Action<JsonObject> edit, CancellationToken cancellationToken)
    {
        string path = Path.Combine(kit.Folder, MixBaseline);
        JsonObject root = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false))?.AsObject()
            ?? throw new CheckFailedException("the baseline is not a JSON object");
        edit(root);
        await kit.WriteAsync(MixBaseline, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken).ConfigureAwait(false);
    }

    private static void AcceptLower(JsonObject root)
    {
        foreach (JsonNode? function in root["functions"]?.AsArray() ?? [])
        {
            if (function?["name"]?.GetValue<string>() == "shout" && function["promises"]?[0] is JsonObject promise)
            {
                promise["acceptedLower"] = true;
                root["assumptionCount"] = (root["assumptionCount"]?.GetValue<int>() ?? 0) + 1;
            }
        }
    }

    private static void AddFlag(JsonObject root) =>
        root["reReview"] = new JsonArray(new JsonObject
        {
            ["function"] = "shout",
            ["promise"] = ShoutPromise,
            ["stop"] = Stop,
        });
}
