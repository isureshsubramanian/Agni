using Agni.Obligations;
using Agni.TestRunner;
using static Agni.Tests.Lemmas.LemmaKit;

namespace Agni.Tests.Lemmas;

internal static class Trial8ChainTests
{
    private const string Chain = "lemma wrong(n: Int)\n    ensures n > 1000\n{\n}\n\nlemma needs_big(n: Int)\n    requires n > 1000\n    ensures n > 999\n{\n}\n\nfn f(n: Int) -> Int\n    requires n >= 0 and n <= 10\n    ensures result > 999\n{\n    wrong(n)\n    needs_big(n)\n    return n\n}\n\nfn main() {\n    print(\"x\")\n}\n";

    private const string Fines = "type Rate = Int where value >= 0 and value <= 1000\n\nlemma later_costs_more(early: Int, late: Int, rate: Rate)\n    requires early >= 0 and early <= 100000\n    requires early <= late and late <= 100000\n    ensures early * rate <= late * rate\n{\n    calc { early * rate <= late * rate }\n}\n\nfn capped(raw: Int, cap: Int) -> Int\n    requires raw >= 0 and cap >= 0\n    ensures result <= raw and result <= cap\n{\n    if raw > cap {\n        return cap\n    }\n    return raw\n}\n\nlemma capped_never_shrinks(small: Int, big: Int, cap: Int)\n    requires small <= big\n    requires small >= 0 and cap >= 0\n    ensures capped(small, cap) <= capped(big, cap)\n{\n    calc { capped(small, cap) <= small <= big }\n}\n\nfn fine(days_late: Int, rate: Rate, cap: Int) -> Int\n    requires days_late >= 0 and days_late <= 100000\n    requires cap >= 0 and cap <= 100000000\n    ensures result >= 0 and result <= cap\n{\n    return capped(days_late * rate, cap)\n}\n\nfn fine_for_later(days_late: Int, extra: Int, rate: Rate, cap: Int) -> Int\n    requires days_late >= 0 and days_late <= 100000\n    requires extra >= 0 and extra <= 100000\n    requires cap >= 0 and cap <= 100000000\n    ensures result >= 0\n{\n    capped_never_shrinks(days_late * rate, (days_late + extra) * rate * rate, cap)\n    return capped((days_late + extra) * rate * rate, cap)\n}\n\nfn main() {\n    print(\"{fine(5, 25, 100)} {fine_for_later(5, 3, 25, 1000)}\")\n}\n";

    [Test(FullGate = true)]
    private static async Task A_promise_that_relies_on_an_unproved_lemma_call_names_it_once(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Chain, cancellationToken);
        const string Root = "it relies on the lemma call wrong(n) on line 16, column 5, which is not proved";
        Check.Equal("at the return on line 18, column 5: " + Root, Promise(report, "f", "ensures result > 999").Reason, "ensures of f");
        Check.Equal("the call on line 17, column 5 in f: " + Root, Promise(report, "needs_big", "requires n > 1000").Reason, "requires of needs_big");
        Check.Equal("its 'requires' is not shown at this call: " + Root, Step(report, "f", "needs_big(n)").Reason, "the second lemma call");
        Check.Contains("the lemma wrong is not proved itself", Step(report, "f", "wrong(n)").Reason);
    }

    [Test(FullGate = true)]
    private static async Task Promises_on_other_functions_name_the_root_lemma_call_without_its_reason(CancellationToken cancellationToken)
    {
        await Task.Yield();
        VerificationReport report = Verify(Fines, cancellationToken);
        const string Root = "it relies on the lemma call capped_never_shrinks(days_late * rate, (days_late + extra) * rate * rate, cap) on line 43, column 5, which is not proved";
        Check.Equal("the call on line 44, column 12 in fine_for_later: " + Root, Promise(report, "capped", "requires raw >= 0 and cap >= 0").Reason, "requires of capped");
        Check.Equal("at the return on line 44, column 5: " + Root, Promise(report, "fine_for_later", "ensures result >= 0").Reason, "ensures of fine_for_later");
        Check.Contains("its 'requires' is not shown at this call", Step(report, "fine_for_later", "capped_never_shrinks").Reason);
    }
}
