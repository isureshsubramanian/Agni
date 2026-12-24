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
    private static async Task Malformed_data_and_match_syntax_is_reported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<string> CheckCase)[] rows =
        [
            ("comma after match arm",
                "    match 1 {\n        1 => print(\"a\"),\n        else => print(\"b\")\n    }",
                static source =>
                {
                    CheckedFile file = CheckBody(source);
                    Diagnostic comma = Only(file, DiagnosticCodes.CommaAfterArm);
                    Check.Equal(",", Underlined(comma), "underlined");
                    FixResult fixedText = FixApplier.Apply(file.Tree.File, [.. file.AllDiagnostics]);
                    Check.Equal(1, fixedText.AppliedFixes, "one fix applied");
                    Check.True(fixedText.Text.Contains("print(\"a\")\n", StringComparison.Ordinal), "comma removed");
                }),
            ("match arms without an opening brace",
                "    match true\n        true => print(\"yes\")\n        false => print(\"no\")",
                static source =>
                {
                    Diagnostic error = Only(CheckBody(source), DiagnosticCodes.MissingToken);
                    Check.Contains("'{' is missing", error.Message);
                }),
            ("match arm without an opening brace in a text hole",
                """    print("{match true true => 1}")""",
                static source =>
                {
                    Diagnostic error = Only(CheckBody(source), DiagnosticCodes.MissingToken);
                    Check.Contains("'{' is missing", error.Message);
                }),
            ("decimal pattern",
                "    let x = 1.5\n    match x {\n        1.5 => print(\"a\")\n        else => print(\"b\")\n    }",
                static source =>
                {
                    CheckedFile file = CheckBody(source);
                    Check.True(Codes(file).Contains("AGNI1150", StringComparison.Ordinal), Codes(file));
                }),
            ("missing field type or closing brace",
                "record Line {\n    name: Text\n    42\n}\n\nfn main() {}\n",
                static source =>
                {
                    CheckedFile file = CheckText(source);
                    Check.Equal("AGNI1151", Codes(file), "codes");
                    CheckedFile open = CheckText("choice Light {\n    Red\n\nfn main() {}\n");
                    Check.True(open.HasErrors, "an unclosed choice is an error");
                    Check.True(open.AllDiagnostics.Count() <= 2, "few errors: " + Codes(open));
                }),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckCase(row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static Task Record_formatting_is_standard_and_idempotent(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("standard layout", Formatter_lays_out_data_and_match_syntax),
                ("idempotence", Formatting_records_twice_changes_nothing),
            ], cancellationToken);

    private static async Task Formatter_lays_out_data_and_match_syntax(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Expected, string Source)[] rows =
        [
            ("records, choices and match",
                "choice Color { Red, Green, Blue }\n\nchoice Shape {\n    Circle(radius: Float)\n    Rect(width: Float, height: Float)\n}\n\n"
                + "record Line {\n    name: Text\n    cents: Int\n    fn total(count: Int) -> Int {\n        return cents * count\n    }\n}\n\n"
                + "fn f(s: Shape) -> Float {\n    return match s {\n        Circle(r) => r\n        Rect(w, h) => {\n            w * h\n        }\n    }\n}\n\n"
                + "fn main() {\n    match -1 {\n        -1 => print(\"a\")\n        else => {\n            print(\"b\")\n        }\n    }\n}\n",
                "choice Color { Red, Green,Blue }\nchoice Shape {\nCircle(radius:Float)\n  Rect( width : Float,height:Float )\n}\n"
                + "record   Line{name:Text\ncents :Int\nfn total(count:Int)->Int{\nreturn cents*count}\n}\n"
                + "fn f(s:Shape)->Float{\nreturn match s{\nCircle( r )=>r\nRect(w,h)=>{ w*h }\n}\n}\n"
                + "fn main(){\nmatch -1 {\n- 1=>print(\"a\")\nelse=>{print(\"b\")}\n}\n}\n"),
            ("multiline choice", "choice Light {\n    Red\n    Green\n}\n", "choice Light {\nRed\n   Green\n}\n"),
            ("multiline record", "record Point {\n    x: Int\n    y: Int\n}\n", "record Point { x: Int\ny: Int }\n"),
            ("commas",
                "record P {\n    x: Int\n    y: Int\n}\n\nchoice Color { Red, Green }\n\nchoice Shape {\n    Circle(radius: Float)\n    Square(side: Float)\n}\n",
                "record P {\n    x: Int,\n    y: Int,\n}\n\nchoice Color { Red, Green }\n\nchoice Shape {\n    Circle(radius: Float),\n    Square(side: Float),\n}\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Same(row.Expected, row.Source);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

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
}
