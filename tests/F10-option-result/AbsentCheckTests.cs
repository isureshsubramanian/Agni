using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.OptionResult;

internal static class AbsentCheckTests
{
    private static readonly string[] UnshowableFailures =
        ["K", "Builder", "fn(Int) -> Int", "Seq<Int>", "Box<K>", "List<Seq<Int>>", "Box<K>?", "Fault<fn(Int) -> Int>"];

    private const string Find = "fn find(name: Text) -> Int? {\n    return None\n}\n\n";

    private const string Parse = "fn parse(text: Text) -> Result<Int, Text> {\n    return Ok(1)\n}\n\n";

    private const string Save = "fn save(ok: Bool) -> Result<Nothing, Text> {\n    return Ok()\n}\n\n";

    [Test(Smoke = true)]
    private static async Task Samples_check_without_errors(CancellationToken cancellationToken)
    {
        foreach (string name in new[] { "absent-lookup", "result-chain" })
        {
            Accepted(CheckText(await AbsentKit.SampleAsync(name, cancellationToken).ConfigureAwait(false)));
        }
    }

    [Test(Smoke = true)]
    private static async Task Unhandled_optional_values_report_context_and_available_fixes(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<Diagnostic>? CheckDetails)[] rows =
        [
            ("assignment in main",
                Find + "fn main() {\n    let n: Int = find(\"tea\")\n}\n",
                static error =>
            {
                Check.Equal("find(\"tea\")", Underlined(error), "underlined");
                Check.Contains("may be absent (Int?)", error.Message);
                Check.Equal(1, error.Fixes.Count, "one fix: the function gives nothing back, so '?' is not offered");
                Check.Equal(".unwrap()", error.Fixes[0].Edits.Single().Replacement);
                Check.True(!error.Fixes[0].IsMachineSafe, "unwrapping can stop the program, so a person decides");
            }),
            ("arithmetic operand",
                Find + "fn main() {\n    let m = (find(\"tea\") + 1) * 2 - 3\n    print(\"{m}\")\n}\n",
                static error =>
            {
                Check.Equal("find(\"tea\")", Underlined(error), "the first operand is named");
            }),
            ("optional-returning function",
                Find + "fn twice(name: Text) -> Int? {\n    let n: Int = find(name)\n    return Some(n * 2)\n}\n",
                static error =>
            {
                Check.SameItems(["?", ".unwrap()"], error.Fixes.Select(f => f.Edits.Single().Replacement), "fixes");
            }),
            ("optional condition",
                "fn flag() -> Bool? {\n    return None\n}\n\nfn main() {\n    if flag() {\n        print(\"yes\")\n    }\n}\n",
                null),
            ("optional field read",
                "record Item {\n    name: Text\n}\n\nfn find() -> Item? {\n    return None\n}\n\nfn main() {\n    print(find().name)\n}\n",
                null),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                Diagnostic error = RejectedWith(row.Source, DiagnosticCodes.AbsentValueNotHandled);
                row.CheckDetails?.Invoke(error);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test(Smoke = true)]
    private static async Task Ignoring_results_is_only_allowed_explicitly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        (string Label, string Source, Action<CheckedFile> CheckDetails)[] rows =
        [
            ("ignored in main",
                Save + "fn main() {\n    save(true)\n}\n",
                static file =>
            {
                Diagnostic error = Only(file, DiagnosticCodes.ResultIgnored);
                Check.Equal("save(true)", Underlined(error), "underlined");
                Check.Equal("let _ = ", error.Fixes.Single().Edits.Single().Replacement);
            }),
            ("ignored in a Result function",
                Save + "fn both() -> Result<Nothing, Text> {\n    save(true)\n    return Ok()\n}\n",
                static file =>
            {
                Diagnostic error = Only(file, DiagnosticCodes.ResultIgnored);
                Check.SameItems(["?", "let _ = "], error.Fixes.Select(f => f.Edits.Single().Replacement), "fixes");
            }),
            ("explicit ignore is allowed", Save + Parse + "fn main() {\n    let _ = save(false)\n    let _ = parse(\"x\")\n}\n", Accepted),
        ];

        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                row.CheckDetails(CheckText(row.Source));
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task An_unhandled_failure_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Parse + "fn main() {\n    let n: Int = parse(\"1\")\n}\n", DiagnosticCodes.FailureNotHandled);
        Check.Contains("may be a failure (Result<Int, Text>)", error.Message);
        Check.Equal(0, error.Fixes.Count, "main cannot pass a failure on and unwrap is not offered for a Result");
    }

    [Test]
    private static Task Question_mark_requires_a_compatible_return_type(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("no enclosing result in main", The_question_mark_in_main_has_nowhere_to_pass_on),
                ("same type name in different files", The_question_mark_names_both_modules),
                ("different failure types", The_question_mark_does_not_change_one_failure_type_into_another),
                ("absence versus failure", The_question_mark_does_not_turn_an_absent_value_into_a_failure),
            ], cancellationToken);

    private static async Task The_question_mark_names_both_modules(CancellationToken cancellationToken)
    {
        using var kit = Agni.Tests.Tooling.CliKit.Open("option-failure-modules");
        await kit.WriteAsync("a.agni", "pub choice Fail { A }\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("b.agni", "pub choice Fail { B }\n", cancellationToken).ConfigureAwait(false);
        await kit.WriteAsync("app.agni", "use a\nuse b\nfn f(x: Result<Int, a.Fail>) -> Result<Int, b.Fail> { return Ok(x?) }\n",
            cancellationToken).ConfigureAwait(false);
        var result = await kit.AgniAsync(cancellationToken, "check", "app.agni").ConfigureAwait(false);
        Check.Equal(1, result.ExitCode, result.Output + result.Error);
        await kit.WriteAsync("option.agni", "use a\nuse b\nfn f(x: Result<Int, a.Fail>) -> b.Fail? {\n    let y = x?\n    return None\n}\n", cancellationToken).ConfigureAwait(false);
        var option = await kit.AgniAsync(cancellationToken, "check", "option.agni").ConfigureAwait(false);
        Check.Equal(1, option.ExitCode, option.Output + option.Error);
        Check.Contains("a.Fail", option.Error);
        Check.Contains("b.Fail?", option.Error);
        Check.Contains("a failure of type a.Fail, but 'f' fails with b.Fail", result.Error);
    }

    private static async Task The_question_mark_in_main_has_nowhere_to_pass_on(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Find + "fn main() {\n    let n = find(\"tea\")?\n    print(\"{n}\")\n}\n", DiagnosticCodes.NowhereToPassOn);
        Check.Equal("?", Underlined(error), "underlined");
        Check.Contains("'main' gives nothing back", error.Message);
    }

    private static async Task The_question_mark_does_not_change_one_failure_type_into_another(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Parse + "fn convert(t: Text) -> Result<Int, Bool> {\n    let n = parse(t)?\n    return Ok(n)\n}\n", DiagnosticCodes.NowhereToPassOn);
        Check.Contains("a failure of type Text, but 'convert' fails with Bool", error.Message);
    }

    private static async Task The_question_mark_does_not_turn_an_absent_value_into_a_failure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        _ = RejectedWith(Find + "fn convert(t: Text) -> Result<Int, Text> {\n    let n = find(t)?\n    return Ok(n)\n}\n", DiagnosticCodes.NowhereToPassOn);
    }

    [Test]
    private static async Task A_question_mark_on_a_plain_value_is_removed_by_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() -> Int? {\n    let n = 5?\n    return Some(n)\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.NothingToPassOn);
        Check.True(error.Fixes.Single().IsMachineSafe, "removing the '?' is safe");
        Check.Contains("let n = 5\n", ApplySafeFixes(file));
    }

    [Test]
    private static async Task None_and_Ok_need_to_know_their_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic none = BodyRejectedWith("    let x = None", DiagnosticCodes.CaseTypeNotKnown);
        Check.Equal("None", Underlined(none), "underlined");
        Diagnostic ok = BodyRejectedWith("    let r = Ok(5)", DiagnosticCodes.CaseTypeNotKnown);
        Check.Contains("how this Result could fail", ok.Message);
        Accepted(CheckBody("    let x: Int? = None\n    let r: Result<Int, Text> = Ok(5)\n    let s = Some(5)\n    print(\"{x} {r} {s}\")"));
    }

    [Test]
    private static async Task A_result_type_needs_two_types_and_a_real_failure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic one = RejectedWith("fn f() -> Result<Int> {\n    return Ok(1)\n}\n", DiagnosticCodes.ResultTypeShape);
        Check.Contains("here it has one type", one.Message);
        _ = RejectedWith("fn f() -> Result<Int, Nothing> {\n    return Ok(1)\n}\n", DiagnosticCodes.ResultTypeShape);
    }

    [Test]
    private static Task Plain_values_get_safe_some_fixes(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("optional argument or assignment", A_plain_value_where_an_absent_one_is_expected_gets_a_safe_wrap),
                ("optional return", A_plain_return_in_an_absent_function_gets_a_safe_some_fix),
            ], cancellationToken);

    private static async Task A_plain_value_where_an_absent_one_is_expected_gets_a_safe_wrap(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckBody("    let t: Int? = 5\n    print(\"{t}\")");
        Diagnostic error = Only(file, DiagnosticCodes.TypeMismatch);
        Check.True(error.Fixes.Single().IsMachineSafe, "wrapping in Some is safe");
        Check.Contains("let t: Int? = Some(5)", ApplySafeFixes(file));
    }

    [Test]
    private static async Task A_match_on_an_absent_value_must_handle_None(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Find + "fn f() -> Int {\n    return match find(\"x\") {\n        Some(n) => n\n    }\n}\n", DiagnosticCodes.MissingCase);
        Check.Contains("None", error.Message);
    }

    [Test]
    private static async Task A_result_without_a_value_is_matched_with_empty_brackets(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string body = "fn main() {\n    match save(true) {\n        Ok => print(\"yes\")\n        Err(e) => print(e)\n    }\n}\n";
        Diagnostic error = RejectedWith(Save + body, DiagnosticCodes.PatternFieldCount);
        Check.Contains("Ok()", error.Message);
    }

    [Test]
    private static Task Unwrap_checks_the_receiver_type(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("plain value fix", Unwrap_on_a_plain_value_is_a_mistake_with_a_fix_that_removes_it),
                ("result allowed", Unwrap_on_a_result_is_allowed),
                ("unshowable failure types", static _ =>
                {
                    foreach (string type in UnshowableFailures)
                    {
                        const string declarations = """
                            keeper K { var n: Int }
                            foreign "System.Text.StringBuilder" { type Builder }
                            record Box<T> { item: T }
                            choice Fault<T> { Item(item: T), Empty }

                            """;
                        foreach (string body in new[]
                        {
                            $"fn take(r: Result<Int, {type}>) -> Int {{ return r.unwrap() }}",
                            "fn take<T>(r: Result<Int, T>) -> Int { return r.unwrap() }\n"
                                + $"fn forward(r: Result<Int, {type}>) -> Int {{ return take(r) }}",
                        })
                        {
                            Diagnostic[] errors = [.. CheckText(declarations + "\n" + body).AllDiagnostics
                                .Where(static diagnostic => diagnostic.Severity == Severity.Error)];
                            Check.Equal(1, errors.Length, DiagnosticText.Format(errors));
                            Diagnostic error = errors[0];
                            Check.Equal(DiagnosticCodes.TypeMismatch.Code, error.Code);
                            Check.Contains("show the error", error.Message);
                            Check.Contains("'match'", error.Message);
                        }
                    }

                    return Task.CompletedTask;
                }),
            ], cancellationToken);

    private static async Task Unwrap_on_a_plain_value_is_a_mistake_with_a_fix_that_removes_it(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = BodyRejectedWith("    let n = 5\n    print(\"{n.unwrap()}\")", DiagnosticCodes.TypeMismatch);
        Check.Equal(string.Empty, error.Fixes.Single().Edits.Single().Replacement);
    }

    private static async Task Unwrap_on_a_result_is_allowed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Parse + "fn main() {\n    print(\"{parse(\"1\").unwrap()}\")\n}\n"));
    }

    private static async Task A_plain_return_in_an_absent_function_gets_a_safe_some_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn pick() -> Int? {\n    return 5\n}\n\nfn main() {\n    print(\"{pick()}\")\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.TypeMismatch);
        Check.True(error.Fixes.Single().IsMachineSafe, "wrapping in Some is safe");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("return Some(5)", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_mistake_inside_Some_gives_one_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        _ = BodyRejectedWith("    let a: Int? = Some(nosuch)\n    print(\"{a}\")", DiagnosticCodes.UnknownName);
    }

    [Test]
    private static async Task Nothing_cannot_be_absent(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("fn f() -> Nothing? {\n    return None\n}\n");
        Check.Equal(1, file.AllDiagnostics.Count(), "one error: " + Codes(file));
    }
}
