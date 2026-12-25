using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Failures;

internal static class FailureChoiceTests
{
    private const string Marked = """
        choice ShopProblem {
            ItemNotFound status 404 "No such item"
            StorageFailed(problem: DbError) from DbError status 500 "Storage failed"
        }
        """;

    [Test]
    private static async Task Contextual_marks_survive_formatting_and_reach_core(CancellationToken cancellationToken)
    {
        string source = Marked + "\nfn from(status: Int) -> Int { return status }\n";
        SyntaxTree tree = Parser.Parse(new SourceFile("shop.agni", source));
        Check.Equal(source, tree.Rebuild());
        FormatResult formatted = Formatter.FormatText(source);
        Check.True(formatted.IsFormatted, formatted.Reason ?? "formatting succeeded");
        Check.Equal(formatted.Text, Formatter.FormatText(formatted.Text).Text);

        foreach (string text in new[] { source, formatted.Text })
        {
            string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("Cannot locate .NET.");
            CheckedProgram checkedProgram = await AgniCompiler.LoadProgramAsync(new SourceFile("shop.agni", text),
                TargetProfiles.Default.WithWeb(), root, cancellationToken).ConfigureAwait(false);
            Check.True(!checkedProgram.HasErrors, DiagnosticText.Format(checkedProgram.AllDiagnostics));
            CoreDataType choice = CoreLowering.Lower(checkedProgram.EntryFile).DataTypes.Single(type => type.Name == "ShopProblem");
            Check.Equal(new ChoiceHttpStatus(404, "No such item"), choice.FindCase("ItemNotFound")?.HttpStatus);
            Check.Equal(new ChoiceHttpStatus(500, "Storage failed"), choice.FindCase("StorageFailed")?.HttpStatus);
        }
    }

    [Test]
    private static async Task Status_diagnostics_cover_numbers_text_and_case_coverage(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Source, DiagnosticCodeInfo? Code, bool IsWeb)[] rows =
        [
            (Marked, FailureChoiceCodes.ChoiceStatusNeedsWeb, false),
            ("choice Problem { Missing status 399 \"absent\" }", FailureChoiceCodes.ChoiceStatusNumber, true),
            ("choice Problem { Missing status 600 \"absent\" }", FailureChoiceCodes.ChoiceStatusNumber, true),
            ("choice Problem { Missing status 401 \"absent\" }", FailureChoiceCodes.ChoiceStatusNumber, true),
            ("choice Problem { Missing status 403 \"absent\" }", FailureChoiceCodes.ChoiceStatusNumber, true),
            ("choice Problem { Missing status 404.0 \"absent\" }", FailureChoiceCodes.ChoiceStatusNumber, true),
            ("choice Problem { Missing status 404 \"{1}\" }", FailureChoiceCodes.ChoiceStatusText, true),
            ("choice Problem { Missing status 404 \"\" }", FailureChoiceCodes.ChoiceStatusText, true),
            ("choice Problem { Missing status 404 \"line\\nline\" }", FailureChoiceCodes.ChoiceStatusText, true),
            ($"choice Problem {{ Missing status 404 \"{new string('a', 201)}\" }}", FailureChoiceCodes.ChoiceStatusText, true),
            ("choice Problem { Missing status 404 \"absent\", Refused }", FailureChoiceCodes.ChoiceStatusMissing, true),
            ($"choice Problem {{ Missing status 400 \"x\", Refused status 599 \"{new string('a', 200)}\" }}", null, true),
        ];

        foreach (var row in rows)
        {
            CheckedFile file = CheckSource(row.Source, row.IsWeb, cancellationToken);
            Diagnostic[] errors = [.. file.AllDiagnostics.Where(issue => issue.Severity == Severity.Error)];
            Check.True(row.Code is null ? errors.Length == 0 : errors.Length > 0 && errors.All(issue => issue.Code == row.Code.Code),
                row.Source + "\n" + DiagnosticText.Format(errors));
        }
    }

    [Test]
    private static async Task Conversion_diagnostics_cover_invalid_declarations_and_unmatched_failures(CancellationToken cancellationToken)
    {
        await Task.Yield();
        const string Inside = "async fn f(db: Database, x: Result<Int, Text>, y: Int?) -> ";
        const string Work = " {\n    let _ = await transaction db { let z = ";
        (string Source, DiagnosticCodeInfo Code, string Help)[] rows =
        [
            ("choice Problem { Missing from Text }", FailureChoiceCodes.ChoiceFromField, "exactly one field of type Text"),
            ("choice Problem { Bad(problem: Int) from Text }", FailureChoiceCodes.ChoiceFromField, "exactly one field of type Text"),
            ("choice Problem { Bad(first: Text, second: Text) from Text }", FailureChoiceCodes.ChoiceFromField, "exactly one field of type Text"),
            ("choice Problem { Bad(problem: Problem) from Problem }", FailureChoiceCodes.ChoiceFromSelf, "of its own type"),
            ("choice Problem { Bad(problem: Text) from Text, Worse(problem: Text) from Text }", FailureChoiceCodes.ChoiceFromTwice, "already converts"),
            ("choice Problem { Bad(problem: Int) from Int }\nfn f(x: Result<Int, Text>) -> Result<Int, Problem> { return Ok(x?) }",
                DiagnosticCodes.NowhereToPassOn, "Give a case of Problem 'from Text'"),
            ("fn f(x: Result<Int, Text>) -> Result<Int, Int> { return Ok(x?) }", DiagnosticCodes.NowhereToPassOn, "only into a choice with a case marked 'from Text'"),
            ("fn f(x: Int?) -> Result<Int, Text> { return Ok(x?) }", DiagnosticCodes.NowhereToPassOn, "'.or_err(problem)?'"),
            ("fn f(x: Int?) -> Result<Int, Text> { return x.or_err(4) }", DiagnosticCodes.TypeMismatch, "'.or_err' here needs a failure of type Text, but this is Int."),
            (Inside + "Result<Int, Int>" + Work + "x? }\n    return Ok(1)\n}", DiagnosticCodes.TransactionFailureType, "only into a choice with a case marked 'from Text'"),
            (Inside + "Int?" + Work + "x? }\n    return Some(1)\n}", DiagnosticCodes.TransactionFailureType, "this fails with Text. Handle it here with 'match'"),
            (Inside + "Result<Int, Text>" + Work + "y? }\n    return Ok(1)\n}", DiagnosticCodes.TransactionFailureType, "'.or_err(problem)?'"),
            (Inside + "Result<Int, DbError>" + Work + "y? }\n    return Ok(1)\n}", DiagnosticCodes.TransactionFailureType, "absent value (Int?). Handle it here with 'match'"),
            ("choice Problem { Bad(problem: Int) status 404 \"x\" from Int }", DiagnosticCodes.UnexpectedToken, "'from Type' comes before 'status 404 \"text\"'"),
            ("choice Problem { Bad(problem: Int) from Int from Text }", DiagnosticCodes.UnexpectedToken, "once"),
            ("choice Problem { Bad(problem: Int) from Int json \"b\" status 404 \"x\" }", DiagnosticCodes.UnexpectedToken, "before or after"),
            ("choice Problem {\n    Bad(problem: Int)\n        from Int\n}", DiagnosticCodes.UnexpectedToken, "on the line of its case"),
            ("choice Problem {\n    Bad\n        status 404 \"x\"\n}", DiagnosticCodes.UnexpectedToken, "on the line of its case"),
        ];

        var database = new DatabaseSettings(DatabaseEngine.Postgres, true, null) { IsDescribing = true };
        foreach (var row in rows)
        {
            SyntaxTree tree = Parser.Parse(new SourceFile("failures.agni", row.Source));
            Diagnostic[] issues = [.. Checker.Check(tree, null, database, true, cancellationToken).AllDiagnostics];
            string shown = row.Source + "\n" + DiagnosticText.Format(issues);
            Check.Equal(row.Code.Code, string.Join(' ', issues.Select(static issue => issue.Code)), shown);
            Check.Contains(row.Help, issues[0].Message);
        }
    }

    [Test]
    private static async Task Damaged_cases_end_with_a_message_and_keep_their_text(CancellationToken cancellationToken)
    {
        string[] rows =
        [
            "choice Problem { Bad(problem: Int not) from Int }",
            "choice Problem { Bad(problem not",
            "choice Problem { Bad(problem: Int if x) status 404 \"x\" }",
            "choice Problem { Bad(problem: Int) from",
            "choice Problem { Bad(problem: Int) from Int status",
            "choice Problem { Bad status 404 \"x",
            "choice Problem { Bad status 404 \"{",
            "choice Problem { Bad from from from status status }",
            "record Item { id: Int }\nfn f(a: Int not) { }",
        ];

        foreach (string row in rows)
        {
            SyntaxTree tree = await Task.Run(() => Parser.Parse(new SourceFile("damaged.agni", row)), cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            Check.Equal(row, tree.Rebuild());
            Check.True(tree.Diagnostics.Count > 0, row);
        }
    }

    internal static CheckedFile CheckSource(string source, bool isWeb, CancellationToken cancellationToken) =>
        Checker.Check(Parser.Parse(new SourceFile("failures.agni", source)), null, null, isWeb, cancellationToken);
}
