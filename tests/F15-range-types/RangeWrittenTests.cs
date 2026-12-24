using Agni.Core;
using Agni.Diagnostics;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.RangeTypes.RangeKit;

namespace Agni.Tests.RangeTypes;

internal static class RangeWrittenTests
{
    private const string Line = "record Line {\n    quantity: Quantity\n}\n\n";

    [Test(Smoke = true)]
    private static Task Written_and_inferred_values_keep_applicable_rules(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("nested types", OwnerDecision277Tests.Inferred_and_written_nested_types_keep_the_expected_rules),
                ("written numbers", OwnerDecision282Tests.Written_numbers_can_keep_widen_or_break_the_inferred_range),
                ("inferred variables", OwnerDecision290Tests.Inferred_variables_follow_the_rules_that_can_be_decided),
                ("invalid written number", A_written_number_that_breaks_the_rule_is_refused_before_running),
                ("base types and nested values", Written_values_are_checked_across_base_types_and_inside_data),
                ("impossible patterns", Impossible_patterns_can_be_removed),
                ("lowered runtime checks", Lowering_keeps_a_runtime_check_only_when_a_written_value_cannot_be_decided),
            ], cancellationToken);

    private static Task Impossible_patterns_can_be_removed(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        foreach ((string type, string rule, string pattern) in new[] { ("Text", "value.length == 3", "\"b\""), ("Int", "value > 0", "-1") })
        {
            string arm = $"        {pattern} => 1\n";
            string source = $"type Code = {type} where {rule}\nfn f(x: Code) -> Int {{\n    return match x {{\n{arm}        else => 0\n    }}\n}}\n";
            Diagnostic error = OnlyError(source, DiagnosticCodes.WrittenValueBreaksRule);
            Check.Contains("can never match and can be removed", error.Message);
            NoErrors(source.Replace(arm, string.Empty, StringComparison.Ordinal));
        }

        return Task.CompletedTask;
    }

    private static async Task A_written_number_that_breaks_the_rule_is_refused_before_running(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic zero = OnlyError(Quantity + "fn main() {\n    let q: Quantity = 0\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule);
        Check.Equal("0", Underlined(zero), "underlined");
        Check.Contains("The value 0 does not fit Quantity where " + Rule, zero.Message);
        Check.Equal("-5", Underlined(OnlyError(Quantity + "fn main() {\n    let q: Quantity = -5\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "negated");
        Check.Equal("1001", Underlined(OnlyError(Quantity + "fn main() {\n    var q: Quantity = 5\n    q = 1001\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "assigned");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn cost(q: Quantity) -> Int {\n    return q\n}\n\nfn main() {\n    print(\"{cost(0)}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "argument");
        Check.Equal("0", Underlined(OnlyError(Quantity + "fn one() -> Quantity {\n    return 0\n}\n", DiagnosticCodes.WrittenValueBreaksRule)), "returned");
        NoErrors(Quantity + "fn main() {\n    let a: Quantity = 1\n    let b: Quantity = 1000\n    print(\"{a + b}\")\n}\n");
    }

    private static async Task Written_values_are_checked_across_base_types_and_inside_data(CancellationToken cancellationToken)
    {
        DiagnosticCase[] cases =
        [
            new("invalid written text in an if branch",
                "type Code = Text where value.length == 3\nfn pick(x: Bool) -> Code {\n    return if x { \"abc\" } else { \"z\" }\n}\n",
                DiagnosticCodes.WrittenValueBreaksRule, Underlined: "\"z\""),
            new("public range over a private base",
                "type Base = Int where value > 0\npub type Code = Base where value < 10\n",
                DiagnosticCodes.PublicSignaturePrivateType, Underlined: "Base", Fix: "pub "),
            new("empty text",
                "type Name = Text where value != \"\"\n\nfn main() {\n    let n: Name = \"\"\n    print(n)\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "The value \"\" does not fit Name where value != \"\""),
            new("nonempty text",
                "type Name = Text where value != \"\"\n\nfn main() {\n    let n: Name = \"ana\"\n    print(n)\n}\n"),
            new("text shorter than length rule",
                "type N = Text where value.length > 2\n\nfn main() {\n    let a: N = \"b\"\n    print(a)\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "The value \"b\" does not fit N where value.length > 2"),
            new("emoji counts as one code point in length rule",
                "type N = Text where value.length > 1\n\nfn main() {\n    let a: N = \"\\u{1F600}\"\n    print(a)\n}\n", DiagnosticCodes.WrittenValueBreaksRule),
            new("text prefix and contains rule",
                "type N = Text where value.starts_with(\"a\") and (value.ends_with(\"z\") or value.contains(\"q\"))\n\nfn main() {\n    let a: N = \"abc\"\n    print(a)\n}\n", DiagnosticCodes.WrittenValueBreaksRule),
            new("text compare_text rule",
                "type N = Text where compare_text(value, \"m\") >= 0\n\nfn main() {\n    let a: N = \"abc\"\n    print(a)\n}\n", DiagnosticCodes.WrittenValueBreaksRule),
            new("valid text with length and methods",
                "type N = Text where value.length > 2 and value.starts_with(\"a\") and value.ends_with(\"z\") and value.contains(\"q\")\n\nfn main() {\n    let a: N = \"a\\u{1F600}qz\"\n    print(a)\n}\n"),
            new("float above limit",
                "type Ratio = Float where value >= 0.0 and value <= 1.0\n\nfn main() {\n    let r: Ratio = 1.5\n    print(\"{r}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "The value 1.5 does not fit Ratio"),
            new("float within limits",
                "type Ratio = Float where value >= 0.0 and value <= 1.0\n\nfn main() {\n    let r: Ratio = 0.25\n    print(\"{r}\")\n}\n"),
            new("byte above limit",
                "type Small = Byte where value < 10\n\nfn main() {\n    let s: Small = 12\n    print(\"{s}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Message: "The value 12 does not fit Small where value < 10"),
            new("byte within limit",
                "type Small = Byte where value < 10\n\nfn main() {\n    let s: Small = 7\n    print(\"{s}\")\n}\n"),
            new("Some",
                Quantity + "fn main() {\n    let q: Quantity? = Some(0)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Underlined: "0"),
            new("Ok",
                Quantity + "fn main() {\n    let q: Result<Quantity, Text> = Ok(0)\n    print(\"{q}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Underlined: "0"),
            new("list item",
                Quantity + "fn main() {\n    let qs: List<Quantity> = [1, 0, 3]\n    print(\"{qs.length}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Underlined: "0"),
            new("record field",
                Quantity + Line + "fn main() {\n    let line = Line(quantity: 0)\n    print(\"{line}\")\n}\n", DiagnosticCodes.WrittenValueBreaksRule,
                Underlined: "0"),
            new("valid nested values",
                Quantity + Line + "fn main() {\n    let line = Line(quantity: 4)\n    let qs: List<Quantity> = [1, 2]\n    let q: Quantity? = Some(9)\n    print(\"{line.quantity} {qs.length} {q}\")\n}\n"),
        ];

        foreach (DiagnosticCase row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            row.CheckResult();
        }
    }

    private static async Task Lowering_keeps_a_runtime_check_only_when_a_written_value_cannot_be_decided(CancellationToken cancellationToken)
    {
        const string SingleReturn = "fn positive(n: Int) -> Bool {\n    return n > 0\n}\n\ntype Pos = Int where positive(value)\n\n";
        const string LocalVariable = "fn all_fine(n: Int) -> Bool {\n    let positive = n > 0\n    return positive\n}\n\ntype Pos = Int where all_fine(value)\n\n";
        const string Zero = "fn main() {\n    let p: Pos = 0\n    print(\"{p}\")\n}\n";
        const string Three = "fn main() {\n    let p: Pos = 3\n    print(\"{p}\")\n}\n";
        (string Label, string Source, bool HasRuntimeCheck, DiagnosticCase[] Diagnostics)[] cases =
        [
            ("direct rule",
                Quantity + "fn cost(q: Quantity) -> Int {\n    return q * 2\n}\n\nfn main() {\n    let q: Quantity = 7\n    print(\"{cost(q)} {cost(500)}\")\n}\n",
                false,
                []),
            ("single return", SingleReturn + Three, false,
                [
                    new("single return with zero", SingleReturn + Zero, DiagnosticCodes.WrittenValueBreaksRule, Underlined: "0"),
                    new("single return with three", SingleReturn + Three),
                ]),
            ("local variable in rule helper", LocalVariable + Three, true,
                [new("rule helper with zero", LocalVariable + Zero)]),
        ];

        foreach (var row in cases)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            foreach (DiagnosticCase diagnostic in row.Diagnostics)
            {
                diagnostic.CheckResult();
            }

            string main = CoreKit.Printed(CoreKit.Lower(row.Source), "main");
            Check.Equal(row.HasRuntimeCheck, main.Contains("check rangerule", StringComparison.Ordinal), $"{row.Label}: runtime rule check in\n{main}");
        }
    }

    private static Diagnostic OnlyError(string text, DiagnosticCodeInfo code) => RangeKit.OnlyError(text, code);
}
