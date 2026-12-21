using System.Text.Json;
using Agni.Obligations;
using Agni.Tests.Foundation;
using Agni.Tests.Tooling;
using Agni.TestRunner;

namespace Agni.Tests.FloatText;

internal static class KitAndJsonTests
{
    [Test]
    private static async Task Kit_covers_the_library_proof_limits_and_diagnostics(CancellationToken cancellationToken)
    {
        (string[] Files, string[] Entries)[] rows =
        [
            (["LANGUAGE.md"], ["Unicode code points", "t[a..b]", "t[i]", "contains(part)", "starts_with(prefix)",
                "ends_with(suffix)", "compare_text(a, b)", "x.is_nan()", "x.is_finite()", "U+FFFD", "{a}{b}"]),
            (["PROOFS.md", "PROOF-MESSAGES.md"], [.. Limits.Coded.Select(entry => entry.Code), "2,147,483,647", "signed zero", "Broken"]),
            (["ERRORS.md"], ["AGNI1005", "AGNI1108", "AGNI2005", "AGNI2009", "AGNI2010", "AGNI2015", "AGNI2100",
                "AGNI3008", "text index out of range", "decimal does not fit in a whole number"]),
        ];
        foreach (var (files, entries) in rows)
        {
            var parts = new List<string>();
            foreach (string file in files)
            {
                string[] lines = await File.ReadAllLinesAsync(
                    Path.Combine(Repo.Root, "skills", "agni", file), cancellationToken).ConfigureAwait(false);
                Check.True(lines.Length < 800, file + " line limit");
                parts.Add(string.Join('\n', lines));
            }

            string text = string.Join('\n', parts);
            string named = string.Join(" and ", files);
            foreach (string entry in entries)
            {
                Check.True(text.Contains(entry, StringComparison.Ordinal), named + " should cover " + entry);
            }
        }
    }

    [Test]
    private static async Task Verify_JSON_exposes_decimal_codes_and_the_text_limitation(CancellationToken cancellationToken)
    {
        const string Source = """
            foreign "System.Math" {
                fn Sqrt(x: Float) -> Float
            }

            fn remainder(x: Float) -> Float
                requires x >= 0.0 and x.is_finite()
                ensures result >= 0.0
            { return x % 2.0 }

            fn rounded(x: Float) -> Int
                requires x >= 0.0 and x <= 1.0
                ensures result == 0 or result == 1
            { return x.round() }

            fn whole(x: Float) -> Int {
                let _ = Sqrt(x)
                return x.round()
            }

            fn unchecked(x: Float) -> Int { return x.round() }

            fn main() {}
            """;
        string text = await SampleTests.SampleAsync("tr4", cancellationToken).ConfigureAwait(false);
        string lemma = await SampleTests.SampleAsync("fr1-lemma", cancellationToken).ConfigureAwait(false);
        using CliKit kit = CliKit.Open("float-text-reasons");
        string path = await kit.WriteAsync("reasons.agni", Source + "\n\n" + text + "\n" + lemma, cancellationToken).ConfigureAwait(false);
        ProcessResult result = await kit.AgniAsync(cancellationToken, "verify", "--json", path).ConfigureAwait(false);
        using JsonDocument document = JsonDocument.Parse(result.Output);
        (string Section, string Function, string Verdict, string? Code, string Reason)[] rows =
        [
            ("promises", "remainder", "not sure", "float-remainder", Limits.FloatRemainder),
            ("promises", "back", "not sure", "float-rounding-error", Limits.FloatRounding),
            ("arithmetic", "whole", "not sure", "float-round-fits", Limits.FloatRoundFits),
            ("arithmetic", "unchecked", "Broken", null, "x = 9.223372036854776e18"),
            ("arithmetic", "rounded", "Proved", null, Verifier.ProvedReason),
            ("promises", "digits", "not sure", "text-of-number", ""),
        ];
        foreach (var (section, function, verdict, code, reason) in rows)
        {
            JsonElement row = document.RootElement.GetProperty(section).EnumerateArray().Single(item =>
                item.GetProperty("function").GetString() == function
                && (section != "promises" || item.GetProperty("text").GetString()!.StartsWith("ensures", StringComparison.Ordinal)));
            string? actual = row.TryGetProperty("reasonCode", out JsonElement field) ? field.GetString() : null;
            Check.Equal(verdict, row.GetProperty("verdict").GetString(), function);
            Check.Equal(code, actual, function + ": " + row.GetProperty("reason").GetString());
            Check.Contains(reason, row.GetProperty("reason").GetString() ?? "");
            if (section == "arithmetic" && function is "rounded" or "whole" or "unchecked")
            {
                Check.Equal(".round()", row.GetProperty("operation").GetString(), function + " names '.round()' as written");
            }
        }
    }
}
