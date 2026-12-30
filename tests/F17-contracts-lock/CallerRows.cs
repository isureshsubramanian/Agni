using System.Text.Json;
using Agni.Cli;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.SpecQuality;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Tooling;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class CallerRows
{
    private const string Price = "fn price(n: Int) -> Int\n    ensures result == n\n{\n    return n\n}\n\n";

    internal static async Task CompareAsync(CancellationToken cancellationToken)
    {
        const string Calls = """
            fn quote(n: Int) -> Int {
                return price(price(n))
            }

            fn invoice(n: Int) -> Int {
                return quote(n)
            }

            fn receipt(n: Int) -> Int {
                return price(quote(n))
            }

            fn other(n: Int) -> Int {
                return n
            }
            """;
        const string Dynamic = "fn apply(f: fn(Int) -> Int, n: Int) -> Int {\n    return f(n)\n}\n\n"
            + "fn quote(n: Int) -> Int {\n    return apply(price, n)\n}\n";
        using CliKit kit = CliKit.Open("f17-callers");
        string path = await kit.WriteAsync("a.baseline.json", BaselineJson(CheckedSheet(
            Price.Replace("== n", ">= 0", StringComparison.Ordinal), "a.agni")), cancellationToken).ConfigureAwait(false);
        byte[] saved = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        (string Source, string[] Direct, string[] Indirect, bool Complete)[] cases =
        [
            (Price + Calls, ["quote", "receipt"], ["invoice"], true),
            (Price + Dynamic, [], [], false),
            ("fn other(n: Int) -> Int {\n    return n\n}\n", [], [], false),
        ];
        foreach (var row in cases)
        {
            await kit.WriteAsync("a.agni", row.Source, cancellationToken).ConfigureAwait(false);
            var json = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--diff", "--json").ConfigureAwait(false);
            Check.Equal(0, json.ExitCode, json.Error);
            using var doc = JsonDocument.Parse(json.Output);
            var comparison = doc.RootElement.GetProperty("comparisons").EnumerateArray().Single();
            var callers = comparison.GetProperty("callers").EnumerateArray().Single();
            Check.Equal("price", callers.GetProperty("function").GetString());
            Check.Equal("currentFile", callers.GetProperty("scope").GetString());
            Check.Equal(row.Complete, doc.RootElement.GetProperty("complete").GetBoolean());
            Check.Equal(row.Complete, callers.GetProperty("complete").GetBoolean());
            Check.Equal(!row.Complete, callers.TryGetProperty("reason", out _));
            Check.SameItems(row.Direct, callers.GetProperty("direct").EnumerateArray().Select(item => item.GetString()));
            Check.SameItems(row.Indirect, callers.GetProperty("indirect").EnumerateArray().Select(item => item.GetString()));

            var text = await kit.AgniAsync(cancellationToken, "contracts", "a.agni", "--diff").ConfigureAwait(false);
            Check.Equal(0, text.ExitCode, text.Error);
            Check.Contains("Callers of price in this file", text.Output);
            Check.Equal(!row.Complete, text.Output.Contains("Caller list incomplete", StringComparison.Ordinal));
            if (row.Complete)
            {
                Check.Contains("Direct    quote, receipt", text.Output);
                Check.Contains("Indirect  invoice", text.Output);
            }

            Check.SameItems(saved, await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false));
        }

        const string Members = """
            record Sale {
                n: Int

                fn amount() -> Int {
                    return n
                }
            }

            record Return {
                n: Int

                fn amount() -> Int {
                    return n
                }
            }

            fn quote(s: Sale) -> Int {
                return s.amount()
            }

            fn other(r: Return) -> Int {
                return r.amount()
            }
            """;
        Check.SameItems(["quote"], Impact(Members, "Sale.amount", cancellationToken).Direct);
        const string Cycle = "fn first(n: Int) -> Int {\n    return second(n)\n}\n\n"
            + "fn second(n: Int) -> Int {\n    return first(n)\n}\n";
        var cycle = Impact(Cycle, "first", cancellationToken);
        Check.SameItems(["second"], cycle.Direct);
        Check.SameItems(Array.Empty<string>(), cycle.Indirect);
        foreach (int size in new[] { 64, 65 })
        {
            string many = Price + string.Concat(Enumerable.Range(0, size).Select(i =>
                FormattableString.Invariant($"fn caller_{i}(n: Int) -> Int {{\n    return price(n)\n}}\n\n")));
            var impact = Impact(many, "price", cancellationToken);
            Check.Equal(64, impact.Direct.Length);
            Check.Equal(size == 64, impact.Complete);
        }
    }

    private static CallerImpact Impact(string source, string name, CancellationToken cancellationToken)
    {
        var tree = Parser.Parse(new SourceFile("callers.agni", source));
        CheckedFile file = Checker.Check(tree);
        Check.True(!file.HasErrors, DiagnosticText.Format(file.AllDiagnostics));
        return CallerIndex.Build(file, SheetBuilder.Build(tree, checkedFile: file), cancellationToken).Of(name, cancellationToken);
    }
}
