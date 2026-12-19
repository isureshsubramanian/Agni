using Agni.Runtime;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Loops;

internal static class LoopRunTests
{
    private const string Count =
        "fn count(n: Int, top: Int) -> Int {\n    var i = 0\n    while i < n\n        invariant i <= top\n        decreases n - i\n    {\n        i += 1\n    }\n    return i\n}\n\n";

    private static Task RunsAsync(string name, string source, string expected, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f21" + name, source, expected, 0, null, cancellationToken);

    private static Task StopsAsync(string name, string source, string expected, string stop, CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync("f21" + name, source, expected, ProgramStop.ExitCode, "Agni stopped the program: " + stop, cancellationToken);

    [Test(Smoke = true)]
    private static Task A_kept_invariant_lets_the_program_run(CancellationToken cancellationToken) =>
        RunsAsync("kept", Count + "fn main() {\n    print(\"{count(3, 3)}\")\n}\n", "3\n", cancellationToken);

    [Test(Smoke = true)]
    private static Task A_broken_invariant_stops_the_program_and_names_the_line(CancellationToken cancellationToken) =>
        StopsAsync(
            "broken",
            Count + "fn main() {\n    print(\"{count(2, 2)}\")\n    print(\"{count(5, 2)}\")\n}\n",
            "2\n",
            "a loop in count broke its promise invariant i <= top at f21broken.agni:4:9",
            cancellationToken);

    [Test]
    private static Task An_invariant_false_when_the_loop_is_first_reached_stops_before_the_body(CancellationToken cancellationToken) =>
        StopsAsync(
            "start",
            "fn count(n: Int) -> Int {\n    var i = 0\n    while i < n\n        invariant i >= 1\n    {\n        print(\"body\")\n        i += 1\n    }\n    return i\n}\n\nfn main() {\n    print(\"{count(2)}\")\n}\n",
            string.Empty,
            "a loop in count broke its promise invariant i >= 1 at f21start.agni:4:9",
            cancellationToken);

    [Test]
    private static Task A_range_loop_checks_its_invariant_each_time_round(CancellationToken cancellationToken) =>
        StopsAsync(
            "range",
            "fn total(n: Int) -> Int {\n    var sum = 0\n    for i in 0..n\n        invariant sum <= 3\n    {\n        print(\"{i}\")\n        sum += i\n    }\n    return sum\n}\n\nfn main() {\n    print(\"{total(5)}\")\n}\n",
            "0\n1\n2\n3\n",
            "a loop in total broke its promise invariant sum <= 3 at f21range.agni:4:9",
            cancellationToken);

    [Test]
    private static Task A_list_loop_runs_with_its_invariant(CancellationToken cancellationToken) =>
        RunsAsync(
            "list",
            "fn total(xs: List<Int>) -> Int {\n    var sum = 0\n    var seen = 0\n    for x in xs\n        invariant seen <= xs.length\n    {\n        sum += x\n        seen += 1\n    }\n    return sum\n}\n\nfn main() {\n    print(\"{total([1, 2, 3])}\")\n}\n",
            "6\n",
            cancellationToken);

    [Test]
    private static Task Forall_and_exists_in_promises_are_checked_when_the_program_runs(CancellationToken cancellationToken) =>
        StopsAsync(
            "quantifiers",
            "fn first(xs: List<Int>) -> Int\n    requires xs.length > 0\n    requires forall x in xs: x > 0\n    ensures exists x in xs: x == result\n{\n    return xs[0]\n}\n\n"
            + "fn main() {\n    print(\"{first([4, 5])}\")\n    print(\"{first([4, -5])}\")\n}\n",
            "4\n",
            "the caller broke the promise requires forall x in xs: x > 0 of first at f21quantifiers.agni:11:13",
            cancellationToken);

    [Test]
    private static Task An_exists_over_a_range_in_an_ensures_is_checked(CancellationToken cancellationToken) =>
        StopsAsync(
            "exists",
            "fn pick(n: Int) -> Int\n    ensures exists i in 0..n: i == result\n{\n    return n\n}\n\nfn main() {\n    print(\"{pick(3)}\")\n}\n",
            string.Empty,
            "pick broke its promise ensures exists i in 0..n: i == result at f21exists.agni:4:5",
            cancellationToken);

    [Test]
    private static Task A_quantifier_over_a_set_and_an_empty_list(CancellationToken cancellationToken) =>
        RunsAsync(
            "sets",
            "fn has(s: Set<Int>, xs: List<Int>) -> Bool\n    requires exists x in s: x == 2\n    requires forall x in xs: x > 100\n    ensures result == s.contains(2)\n{\n    return s.contains(2)\n}\n\n"
            + "fn main() {\n    print(\"{has(Set([1, 2]), [])}\")\n}\n",
            "true\n",
            cancellationToken);

    [Test]
    private static Task A_function_with_decreases_runs_as_before(CancellationToken cancellationToken) =>
        RunsAsync(
            "recursion",
            "fn down(n: Int) -> Int\n    requires n >= 0\n    decreases n\n{\n    if n == 0 {\n        return 0\n    }\n    return down(n - 1) + 1\n}\n\nfn main() {\n    print(\"{down(4)}\")\n}\n",
            "4\n",
            cancellationToken);
}
