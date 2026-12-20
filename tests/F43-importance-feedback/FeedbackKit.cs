using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Lock;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.ImportanceFeedback;

internal static class FeedbackKit
{
    public const string Bank = "feedback-bank.agni";

    public const string BankBaseline = "feedback-bank.baseline.json";

    public const string EnsuresStop = "Agni stopped the program: withdraw broke its promise ensures result >= 0 at feedback-bank.agni:6:5";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F43-importance-feedback", "Samples", name);

    public static async Task<string> CopyBankAsync(CliKit kit, CancellationToken cancellationToken)
    {
        string text = await File.ReadAllTextAsync(SamplePath(Bank), cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync(Bank, text, cancellationToken).ConfigureAwait(false);
        return text;
    }

    public static async Task ApproveAsync(CliKit kit, CancellationToken cancellationToken)
    {
        ProcessResult result = await kit.AgniAsync(cancellationToken, "contracts", Bank, "--approve").ConfigureAwait(false);
        Check.Equal(0, result.ExitCode, "approved: " + result.Error);
    }

    public static async Task<CliKit> ApprovedBankAsync(string name, CancellationToken cancellationToken)
    {
        CliKit kit = CliKit.Open(name);
        await CopyBankAsync(kit, cancellationToken).ConfigureAwait(false);
        await ApproveAsync(kit, cancellationToken).ConfigureAwait(false);
        return kit;
    }

    public static Task<string> BaselineAsync(CliKit kit, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(Path.Combine(kit.Folder, BankBaseline), cancellationToken);

    public static async Task MarkImportantAsync(CliKit kit, CancellationToken cancellationToken, params string[] names)
    {
        JsonObject root = JsonNode.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false))!.AsObject();
        root["important"] = new JsonArray([.. names.Select(static n => (JsonNode?)JsonValue.Create(n))]);
        await kit.WriteAsync(BankBaseline, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), cancellationToken).ConfigureAwait(false);
    }

    public static async Task RecordWithdrawQualityAsync(CliKit kit, CancellationToken cancellationToken)
    {
        string source = await File.ReadAllTextAsync(Path.Combine(kit.Folder, Bank), cancellationToken).ConfigureAwait(false);
        SyntaxTree tree = Parser.Parse(new SourceFile(Bank, source));
        SheetFunction function = SheetBuilder.Build(tree, checkedFile: Checker.Check(tree)).Functions.First(f => f.Name == "withdraw");
        var opinion = new SecondOpinionRecord(
            SecondOpinion.PromiseFingerprint(new SpecSource(Bank, source), "withdraw")!, "recorded-a", "recorded-b", SecondOpinionRecord.Agree, []);
        var record = new QualityRecord(QualityRecord.Fingerprint(function), true, opinion, new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal));
        JsonObject root = JsonNode.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false))!.AsObject();
        root["quality"] = new JsonObject { ["withdraw"] = JsonSerializer.SerializeToNode(record, QualityRecord.JsonOptions) };
        await kit.WriteAsync(BankBaseline, root.ToJsonString(), cancellationToken).ConfigureAwait(false);
    }

    public static async Task<JsonElement[]> FlagsAsync(CliKit kit, CancellationToken cancellationToken)
    {
        using JsonDocument doc = JsonDocument.Parse(await BaselineAsync(kit, cancellationToken).ConfigureAwait(false));
        return doc.RootElement.TryGetProperty("reReview", out JsonElement list)
            ? [.. list.EnumerateArray().Select(static e => e.Clone())]
            : [];
    }

    public static string BankBaselineJson(string extra)
    {
        string source = File.ReadAllText(SamplePath(Bank));
        string json = Contracts.ContractsKit.BaselineJson(Contracts.ContractsKit.Sheet(source, Bank));
        int end = json.LastIndexOf('}');
        return json[..end].TrimEnd() + (extra.Length == 0 ? string.Empty : ",\n" + extra) + "\n}";
    }
}
