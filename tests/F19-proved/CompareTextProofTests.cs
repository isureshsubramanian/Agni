using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Proved.ProvedKit;

namespace Agni.Tests.Proved;

internal static class CompareTextProofTests
{
    private const string Source =
        "fn same(a: Text) -> Int\n    ensures result == 0\n{\n    return compare_text(a, a)\n}\n\n"
        + "fn small(a: Text, b: Text) -> Int\n    ensures result >= 0 - 1 and result <= 1\n{\n    return compare_text(a, b)\n}\n\n"
        + "fn flip(a: Text, b: Text) -> Bool\n    ensures result\n{\n    return compare_text(a, b) == 0 - compare_text(b, a)\n}\n\n"
        + "fn wrong(a: Text, b: Text) -> Int\n    ensures result == 1\n{\n    return compare_text(a, b)\n}\n\n"
        + "fn equal_means_zero(a: Text, b: Text) -> Int\n    requires a == b\n    ensures result == 0\n{\n    return compare_text(a, b)\n}\n";

    [Test(Smoke = true)]
    private static Task Compare_text_promise_verdicts(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("known facts", The_known_facts_of_compare_text_are_proved),
                ("unsupported promises", Other_promises_about_compare_text_stay_not_sure),
            ],
            cancellationToken);

    private static async Task The_known_facts_of_compare_text_are_proved(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Source, cancellationToken);
        IsProved(report, "same", "ensures result == 0");
        IsProved(report, "small", "ensures result >= 0 - 1 and result <= 1");
        IsProved(report, "flip", "ensures result");
        IsProved(report, "equal_means_zero", "ensures result == 0");
        EveryProofPassesTheKernel(report);
    }

    private static async Task Other_promises_about_compare_text_stay_not_sure(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Source, cancellationToken);
        foreach ((string function, string text) in (ValueTuple<string, string>[])[("wrong", "ensures result == 1")])
        {
            PromiseVerdict verdict = Promise(report, function, text);
            Check.True(!verdict.Proved && !verdict.IsBroken, $"'{text}' of {function} is not sure, but it is {(verdict.Proved ? "Proved" : "Broken")}");
            Check.Contains(Limits.DecimalsAndText, verdict.Reason);
        }
    }
}
