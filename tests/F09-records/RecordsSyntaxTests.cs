using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Tooling.FormatterKit;

namespace Agni.Tests.Records;

internal static class RecordsSyntaxTests
{
    [Test(Smoke = true)]
    private static async Task Records_choices_and_match_parse_without_problems(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "order", "shapes", "nested" })
        {
            string text = await RecordsKit.SampleAsync(name, cancellationToken).ConfigureAwait(false);
            SyntaxTree tree = Parser.Parse(new SourceFile(name + ".agni", text));
            Check.Equal(0, tree.Diagnostics.Count, name + ": " + DiagnosticText.Format(tree.Diagnostics));
            Check.Equal(text, tree.Rebuild(), name + ": the tree keeps every character");
        }
    }

    [Test]
    private static async Task A_comma_after_an_arm_is_removed_by_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    match 1 {\n        1 => print(\"a\"),\n        else => print(\"b\")\n    }");
        Diagnostic comma = Only(file, DiagnosticCodes.CommaAfterArm);
        Check.Equal(",", Underlined(comma), "underlined");
        FixResult fixedText = FixApplier.Apply(file.Tree.File, [.. file.AllDiagnostics]);
        Check.Equal(1, fixedText.AppliedFixes, "one fix applied");
        Check.True(fixedText.Text.Contains("print(\"a\")\n", StringComparison.Ordinal), "comma removed");
    }

    [Test]
    private static async Task A_decimal_pattern_is_not_allowed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let x = 1.5\n    match x {\n        1.5 => print(\"a\")\n        else => print(\"b\")\n    }");
        Check.True(Codes(file).Contains("AGNI1150", StringComparison.Ordinal), Codes(file));
    }

    [Test]
    private static async Task A_missing_field_type_or_brace_is_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("record Line {\n    name: Text\n    42\n}\n\nfn main() {}\n");
        Check.Equal("AGNI1151", Codes(file), "codes");
        CheckedFile open = CheckText("choice Light {\n    Red\n\nfn main() {}\n");
        Check.True(open.HasErrors, "an unclosed choice is an error");
        Check.True(open.AllDiagnostics.Count() <= 2, "few errors: " + Codes(open));
    }

    [Test(Smoke = true)]
    private static async Task Formatter_lays_out_records_choices_and_match(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same(
            "choice Color { Red, Green, Blue }\n\nchoice Shape {\n    Circle(radius: Float)\n    Rect(width: Float, height: Float)\n}\n\n"
            + "record Line {\n    name: Text\n    cents: Int\n    fn total(count: Int) -> Int {\n        return cents * count\n    }\n}\n\n"
            + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle(r) => r\n        Rect(w, h) => {\n            w * h\n        }\n    }\n}\n\n"
            + "fn main() {\n    match -1 {\n        -1 => print(\"a\")\n        else => {\n            print(\"b\")\n        }\n    }\n}\n",
            "choice Color { Red, Green,Blue }\nchoice Shape {\nCircle(radius:Float)\n  Rect( width : Float,height:Float )\n}\n"
            + "record   Line{name:Text\ncents :Int\nfn total(count:Int)->Int{\nreturn cents*count}\n}\n"
            + "fn f(s:Shape)->Float{\nreturn match s{\nCircle( r )=>r\nRect(w,h)=>{ w*h }\n}\n}\n"
            + "fn main(){\nmatch -1 {\n- 1=>print(\"a\")\nelse=>{print(\"b\")}\n}\n}\n");
    }

    [Test]
    private static async Task Formatting_records_twice_changes_nothing(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "order", "shapes", "nested" })
        {
            string text = await RecordsKit.SampleAsync(name, cancellationToken).ConfigureAwait(false);
            string once = Format(text);
            Check.Equal(text, once, name + " is already in the standard layout");
            Check.Equal(once, Format(once), name + " formats the same twice");
        }
    }

    [Test]
    private static async Task A_choice_written_over_several_lines_keeps_one_case_per_line(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Same("choice Light {\n    Red\n    Green\n}\n", "choice Light {\nRed\n   Green\n}\n");
        Same("record Point {\n    x: Int\n    y: Int\n}\n", "record Point { x: Int\ny: Int }\n");
    }
}
