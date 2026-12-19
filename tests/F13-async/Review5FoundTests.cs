using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Tests.Foreign;
using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;

namespace Agni.Tests.Async;

internal static class Review5FoundTests
{
    [Test(FullGate = true)]
    private static async Task An_unwrapped_text_failure_with_a_line_break_still_stops_with_one_line(CancellationToken cancellationToken)
    {
        const string Source = "async fn get() -> Result<Int, Text> {\n    return Err(\"one\\ntwo\")\n}\n\n"
            + "async fn main() {\n    let r = await get()\n    let v = r.unwrap()\n    print(\"{v}\")\n}\n";

        CoreKit.Run interpreted = await BindingKit.InterpretAsync(Source, "f13r5unwrapline.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, interpreted.Result.ExitCode ?? -1, "interpreter exit code");
        string interpretedStop = interpreted.Result.StopMessage ?? string.Empty;
        Check.True(
            interpretedStop.StartsWith("Agni stopped the program: unwrapped a failure: ", StringComparison.Ordinal)
            && interpretedStop.IndexOf('\n', StringComparison.Ordinal) == interpretedStop.Length - 1,
            "D-221: the stop is one line, but the interpreter wrote:\n" + interpretedStop);

        using CodeGenKit kit = CodeGenKit.Open("f13r5unwrapline");
        ProcessResult run = await kit.CompileAndRunAsync(Source, "f13r5unwrapline.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "compiled exit code");
        Check.True(
            run.Error.IndexOf('\n', StringComparison.Ordinal) == run.Error.Length - 1,
            "D-221: the stop is one line, but the compiled program wrote:\n" + run.Error);
        Check.Equal(interpretedStop, run.Error, "the same stop both ways");
    }

    [Test(FullGate = true)]
    private static async Task A_stray_mut_after_await_gives_one_error_and_no_wrong_await_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "async fn a() -> Int {\n    return 1\n}\n\nasync fn main() {\n    let x = await mut a()\n    print(\"{x}\")\n}\n");
        Check.True(
            file.AllDiagnostics.Count() == 1 && file.AllDiagnostics.First().Code == "AGNI1104",
            "D-193: one mistake, one error; got:\n" + DiagnosticText.Format(file.AllDiagnostics));
        Check.True(
            !file.AllDiagnostics.Any(d => d.Fixes.Any(f => f.IsMachineSafe && f.Edits.Any(e => e.Replacement == "await "))),
            "no machine-safe fix may insert a second 'await' into 'await mut a()'");
    }

    [Test(FullGate = true)]
    private static async Task An_absent_value_inside_a_type_refused_for_double_question_marks_gives_no_follow_on_error(CancellationToken cancellationToken)
    {
        await Task.Yield();
        RejectedWith(
            "fn f() -> Result<Int??, Text> {\n    return Ok(None)\n}\n\nfn main() {\n    print(\"{f()}\")\n}\n",
            DiagnosticCodes.AbsentTwice);
        RejectedWith(
            "record R {\n    a: Int??\n}\n\nfn main() {\n    let r = R(a: None)\n    print(\"{r}\")\n}\n",
            DiagnosticCodes.AbsentTwice);
    }
}
