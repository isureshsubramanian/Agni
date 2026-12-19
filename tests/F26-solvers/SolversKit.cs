using System.Text.Json;
using Agni.Core;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Prover;
using Agni.TestRunner;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.Tests.Proved;
using Agni.Tests.Tooling;

namespace Agni.Tests.Solvers;

internal enum Today
{
    Proved,
    NotSure,
    Broken,
}

internal sealed record Row(string Function, Today Expected, string Piece, string Code = "", string Says = "");

internal sealed record JsonRow(string Function, string Verdict, string Code, string Says);

internal static class SolversKit
{
    public const string Works = "works today";

    public const string MustRefuse = "false, never Proved";

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F26-solvers", "Samples", "f26-" + name + ".agni");

    public static Task<string> SampleAsync(string name, CancellationToken cancellationToken) =>
        File.ReadAllTextAsync(SamplePath(name), cancellationToken);

    public static async Task<VerificationReport> VerifySampleAsync(string name, CancellationToken cancellationToken)
    {
        string source = await SampleAsync(name, cancellationToken).ConfigureAwait(false);
        return await Counterexamples.VerifyAsync(CoreKit.Lower(source, "f26-" + name + ".agni"), runMain: true, new ReplayRuns(), null, cancellationToken).ConfigureAwait(false);
    }

    public static PromiseVerdict Ensures(VerificationReport report, string function)
    {
        PromiseVerdict[] found = [.. report.Promises.Where(p => p.Promise.Kind == CorePromiseKind.Ensures && string.Equals(p.Function, function, StringComparison.Ordinal))];
        return found.Length == 1
            ? found[0]
            : throw new CheckFailedException($"expected one 'ensures' on {function}, found {found.Length}");
    }

    public static void CheckRows(VerificationReport report, IReadOnlyList<Row> rows)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(rows);
        Check.SameItems(
            rows.Select(static r => r.Function).Order(StringComparer.Ordinal),
            report.Promises.Where(static p => p.Promise.Kind == CorePromiseKind.Ensures).Select(static p => p.Function).Order(StringComparer.Ordinal),
            "every 'ensures' in the sample has exactly one row");
        foreach (Row row in rows)
        {
            PromiseVerdict verdict = Ensures(report, row.Function);
            string label = row.Function + " (" + row.Piece + ")";
            switch (row.Expected)
            {
                case Today.Proved:
                    Check.True(verdict.Proved, label + " is Proved, but it is " + Describe(verdict));
                    break;
                case Today.NotSure:
                    Check.True(!verdict.Proved && !verdict.IsBroken, label + " is not sure, but it is " + Describe(verdict));
                    Check.Equal(row.Code, SolverReason.CodeIn(verdict.Reason) ?? "", label + " reason code; reason: " + verdict.Reason);
                    if (row.Says.Length > 0)
                    {
                        Check.Contains(row.Says, verdict.Reason);
                    }

                    break;
                default:
                    Check.True(verdict.IsBroken && !verdict.Proved, label + " is Broken, but it is " + Describe(verdict));
                    if (row.Says.Length > 0)
                    {
                        Check.Equal(row.Says, verdict.Counterexample!.Shown, label + " inputs");
                    }

                    break;
            }
        }

        ProvedKit.EveryProofPassesTheKernel(report);
    }

    public static string Describe(PromiseVerdict verdict) =>
        verdict.Proved ? "Proved" : verdict.IsBroken ? "Broken with " + verdict.Counterexample!.Shown : "not sure: " + verdict.Reason;

    public static async Task<IReadOnlyList<JsonRow>> VerifyJsonAsync(string sample, CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f26-" + sample);
        await kit.WriteAsync(sample + ".agni", await SampleAsync(sample, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", sample + ".agni", "--json").ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        var rows = new List<JsonRow>();
        foreach (JsonElement entry in document.RootElement.GetProperty("promises").EnumerateArray())
        {
            if (string.Equals(entry.GetProperty("kind").GetString(), "ensures", StringComparison.Ordinal))
            {
                rows.Add(Read(entry, "promise"));
            }
        }

        foreach (JsonElement entry in document.RootElement.GetProperty("proofSteps").EnumerateArray())
        {
            rows.Add(Read(entry, "step " + entry.GetProperty("text").GetString()));
        }

        return rows;
    }

    private static JsonRow Read(JsonElement entry, string what) =>
        new(
            entry.GetProperty("function").GetString() + " " + what,
            entry.GetProperty("verdict").GetString()!,
            entry.TryGetProperty("reasonCode", out JsonElement code) ? code.GetString()! : "",
            entry.GetProperty("reason").GetString()!);
}
