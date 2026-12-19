using Agni.Diagnostics;
using Agni.Semantics;
using Agni.TestRunner;
using static Agni.Tests.Functions.CheckerKit;
using static Agni.Tests.Promises.PromiseKit;

namespace Agni.Tests.Promises;

internal static class PromiseCheckTests
{
    private const string Noted = "fn noted(n: Int) -> Int {\n    print(\"n is {n}\")\n    return n\n}\n\n";

    private static string Half(string promise) => "fn half(n: Int) -> Int\n    " + promise + "\n{\n    return n / 2\n}\n";

    [Test(Smoke = true)]
    private static async Task The_samples_check_without_errors(CancellationToken cancellationToken)
    {
        Accepted(CheckText(await PromiseKit.SampleAsync("bank", cancellationToken).ConfigureAwait(false)));
        Accepted(CheckText(Withdraw));
    }

    [Test(Smoke = true)]
    private static async Task A_promise_that_calls_a_printing_function_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Noted + Half("requires noted(n) > 0"), DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("noted", Underlined(error), "underlined");
        Check.Contains("'noted' writes output with 'print'", error.Message);
    }

    [Test]
    private static async Task A_side_effect_deep_inside_a_called_function_is_found_and_the_chain_named(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(
            Noted + "fn twice(n: Int) -> Int {\n    return noted(n) * 2\n}\n\nfn outer(n: Int) -> Int {\n    return twice(n) + 1\n}\n\n" + Half("ensures outer(result) > 0"),
            DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("outer", Underlined(error), "underlined");
        Check.Contains("'outer' calls 'twice', which calls 'noted', which writes output with 'print'", error.Message);
    }

    [Test]
    private static async Task Functions_that_call_each_other_are_judged_correctly(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string pair = "fn even(n: Int) -> Bool {\n    if n == 0 {\n        return true\n    }\n    return odd(n - 1)\n}\n\n"
            + "fn odd(n: Int) -> Bool {\n    if n == 0 {\n        return false\n    }\n    return even(n - 1)\n}\n\n";
        Accepted(CheckText(pair + Half("requires even(n)")));
        string noisy = pair.Replace("return false", "print(\"odd\")\n        return false", StringComparison.Ordinal);
        Diagnostic error = RejectedWith(noisy + Half("requires even(n)"), DiagnosticCodes.PromiseHasSideEffect);
        Check.Contains("'even' calls 'odd', which writes output with 'print'", error.Message);
    }

    [Test]
    private static async Task A_promise_that_calls_dotnet_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText("foreign \"System.Math\" {\n    fn Abs(n: Int) -> Int\n}\n\n" + Half("requires Abs(n) < 100"));
        Diagnostic error = file.AllDiagnostics.Single(d => d.Severity == Severity.Error);
        Check.Equal(DiagnosticCodes.PromiseHasSideEffect.Code, error.Code, "code");
        Check.Equal("Abs", Underlined(error), "underlined");
        Check.Contains("through 'foreign'", error.Message);
    }

    [Test]
    private static async Task Print_on_its_own_line_inside_a_promise_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Half("requires if n > 0 {\n        print(\"checking\")\n        true\n    } else {\n        false\n    }"), DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("print", Underlined(error), "underlined");
    }

    [Test]
    private static async Task A_promise_cannot_change_a_mut_parameter_or_pass_it_with_mut(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic change = RejectedWith(
            "fn grow(mut n: Int)\n    ensures if n > 0 {\n        n = 0\n        true\n    } else {\n        true\n    }\n{\n    n += 1\n}\n",
            DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("n", Underlined(change), "underlined");
        Check.Contains("cannot change 'n'", change.Message);
        Diagnostic marker = RejectedWith(
            "fn reset(mut n: Int) -> Bool {\n    n = 0\n    return true\n}\n\nfn grow(mut n: Int)\n    ensures reset(mut n)\n{\n    n += 1\n}\n",
            DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("mut", Underlined(marker), "underlined");
    }

    [Test]
    private static async Task A_promise_cannot_change_a_field_of_the_record(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(
            "record Counter {\n    count: Int\n\n    mut fn add(n: Int)\n        ensures if n > 0 {\n            count += 1\n            true\n        } else {\n            true\n        }\n    {\n        count += n\n    }\n}\n",
            DiagnosticCodes.PromiseHasSideEffect);
        Check.Equal("count", Underlined(error), "underlined");
    }

    [Test]
    private static async Task Changing_a_value_made_inside_the_promise_is_allowed(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Accepted(CheckText(Half("ensures if n > 0 {\n        var twice = result\n        twice *= 2\n        twice <= n\n    } else {\n        true\n    }")));
    }

    [Test(Smoke = true)]
    private static async Task Result_in_a_requires_line_is_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Half("requires result >= 0"), DiagnosticCodes.ResultOutsideEnsures);
        Check.Equal("result", Underlined(error), "underlined");
        Check.Contains("no 'result' yet", error.Message);
    }

    [Test]
    private static async Task Result_in_the_body_and_in_a_function_that_gives_nothing_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic body = BodyRejectedWith("    let r = result", DiagnosticCodes.ResultOutsideEnsures);
        Check.Contains("exists only in an 'ensures' line", body.Message);
        Diagnostic nothing = RejectedWith("fn show(n: Int)\n    ensures result == n\n{\n    print(\"{n}\")\n}\n", DiagnosticCodes.ResultOutsideEnsures);
        Check.Contains("'show' gives nothing back", nothing.Message);
    }

    [Test]
    private static async Task Old_outside_ensures_and_old_inside_old_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic requires = RejectedWith(Half("requires old(n) > 0"), DiagnosticCodes.OldOutsideEnsures);
        Check.Equal("old", Underlined(requires), "underlined");
        Diagnostic body = BodyRejectedWith("    var n = 1\n    n += 1\n    print(\"{old(n)}\")", DiagnosticCodes.OldOutsideEnsures);
        Check.Contains("keep the starting value in a 'let'", body.Message);
        Diagnostic nested = RejectedWith(Half("ensures old(old(n)) == n"), DiagnosticCodes.OldOutsideEnsures);
        Check.Contains("cannot hold another 'old(...)'", nested.Message);
        Diagnostic withResult = RejectedWith(Half("ensures old(result) == n"), DiagnosticCodes.ResultOutsideEnsures);
        Check.Contains("cannot hold 'result'", withResult.Message);
    }

    [Test]
    private static async Task Return_and_question_mark_inside_a_promise_are_rejected(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic leaves = RejectedWith(Half("ensures if n > 0 {\n        return 1\n    } else {\n        true\n    }"), DiagnosticCodes.PromiseLeaves);
        Check.Equal("return", Underlined(leaves), "underlined");
        Diagnostic mark = RejectedWith(
            "fn find(n: Int) -> Int? {\n    return None\n}\n\n" + Half("requires find(n)? > 0").Replace("fn half(n: Int) -> Int", "fn half(n: Int) -> Int?", StringComparison.Ordinal).Replace("return n / 2", "return Some(n / 2)", StringComparison.Ordinal),
            DiagnosticCodes.PromiseLeaves);
        Check.Equal("?", Underlined(mark), "underlined");
    }

    [Test]
    private static async Task A_promise_must_be_a_bool(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Half("ensures result + 1"), DiagnosticCodes.TypeMismatch);
        Check.Contains("The condition of 'ensures' must be a Bool", error.Message);
    }

    [Test]
    private static async Task A_mistake_inside_a_promise_is_reported_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic error = RejectedWith(Half("requires nn > 0"), DiagnosticCodes.UnknownName);
        Check.Equal("nn", Underlined(error), "underlined");
        Check.Equal(
            DiagnosticCodes.ResultOutsideEnsures.Code + "," + DiagnosticCodes.UnknownName.Code,
            Codes(CheckText("fn half(n: Int) -> Int\n    requires result > 0\n    ensures zz > 0\n{\n    return n / 2\n}\n")));
    }

    [Test]
    private static async Task Requires_on_main_is_refused_and_decreases_is_not_yet_supported(CancellationToken cancellationToken)
    {
        await Task.Yield();
        Diagnostic main = RejectedWith("fn main()\n    requires true\n{\n    print(\"hi\")\n}\n", DiagnosticCodes.RequiresOnMain);
        Check.Equal("requires", Underlined(main), "underlined");
        Check.Contains("no Agni code calls 'main'", main.Message);
        RejectedWith("async fn main()\n    requires true\n{\n    print(\"hi\")\n}\n", DiagnosticCodes.RequiresOnMain);
        Accepted(CheckText("fn main()\n    ensures true\n{\n    print(\"hi\")\n}\n"));
        CheckedFile decreases = CheckText("fn down(n: Int) -> Int\n    decreases n\n{\n    return n\n}\n");
        Check.Equal(DiagnosticCodes.NotYetSupported.Code, Codes(decreases));
    }

    [Test]
    private static async Task Requires_after_ensures_is_moved_up_by_a_safe_fix(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckText(
            "fn half(n: Int) -> Int\n    ensures result >= 0\n    requires n >= 0\n    ensures result <= n\n    requires n < 100\n{\n    return n / 2\n}\n\nfn main() {\n    print(\"{half(4)}\")\n}\n");
        Diagnostic error = Only(file, DiagnosticCodes.RequiresAfterEnsures);
        Check.Equal("requires", Underlined(error), "underlined");
        Check.True(error.Fixes.Single().IsMachineSafe, "moving the line keeps every promise");
        string fixedText = ApplySafeFixes(file);
        Check.Contains("fn half(n: Int) -> Int\n    requires n >= 0\n    requires n < 100\n    ensures result >= 0\n    ensures result <= n\n{", fixedText);
        Accepted(CheckText(fixedText));
    }

    [Test]
    private static async Task A_promise_on_a_dotnet_binding_is_refused_for_good(CancellationToken cancellationToken)
    {
        Diagnostic error = await Agni.Tests.Foreign.BindingKit.RejectedWithAsync(
            "foreign \"System.Math\" {\n    fn Abs(number: Int) -> Int\n        requires number > 0\n}\n\nfn main() {\n    print(\"{Abs(-1)}\")\n}\n",
            DiagnosticCodes.PromiseOnBinding,
            cancellationToken).ConfigureAwait(false);
        Check.Equal("requires", Underlined(error), "underlined");
        Check.True(!error.Message.Contains("not yet", StringComparison.Ordinal), "a decided refusal (D-25, D-233)");
    }
}
