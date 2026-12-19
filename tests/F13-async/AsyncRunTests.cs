using Agni.TestRunner;

namespace Agni.Tests.Async;

internal static class AsyncRunTests
{
    [Test(Smoke = true)]
    private static Task Awaits_in_sequence_run_in_order_the_same_both_ways(CancellationToken cancellationToken) =>
        AsyncKit.SampleRunsAsync(
            "async-sequence",
            "step a\nstep b\na 2 b 4\nhello!\nstep c\ntotal 25\nlabel 1\nstep d\nn1 4\nasked true\nasked false\nasked false\n"
            + "step loop\nstep loop\nstep loop\nstep loop\ncount 3\nlap 0!\nlap 1!\nasked true\nstep yes\nkind 10\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Failures_and_absent_values_pass_across_an_await_the_same_both_ways(CancellationToken cancellationToken) =>
        AsyncKit.SampleRunsAsync(
            "async-failures",
            "first ok: 250\ntotal 500\nfirst ok: 250\nno price for milk\ntoo big: 900\nSome(6) None\nErr(Missing(name: \"bread\"))\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_dotnet_method_that_finishes_later_is_waited_for_and_its_error_becomes_a_value(CancellationToken cancellationToken) =>
        AsyncKit.SampleRunsAsync(
            "async-dotnet",
            "waited 20 ms\nOk()\ncould not wait: a .NET method failed in System.Threading.Tasks.Task.Delay (System.ArgumentOutOfRangeException)\n",
            cancellationToken);

    [Test]
    private static Task A_records_own_async_functions_are_awaited(CancellationToken cancellationToken) =>
        AsyncKit.SampleRunsAsync("async-record", "3 items, 480 cents\n480\n", cancellationToken);

    [Test]
    private static Task An_async_main_without_any_await_runs(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync("plainmain", "async fn main() {\n    print(\"hi\")\n}\n", "hi\n", cancellationToken);

    [Test]
    private static Task An_overflow_inside_an_async_function_stops_the_program_at_its_line(CancellationToken cancellationToken) =>
        AsyncKit.StopsAsync(
            "overflow",
            "async fn grow(n: Int) -> Int {\n    return n * 2\n}\n\nasync fn main() {\n    let a = await grow(3)\n    print(\"{a}\")\n    let b = await grow(9223372036854775807)\n    print(\"never {b}\")\n}\n",
            "6\n",
            "Agni stopped the program: whole-number overflow in 9223372036854775807 * 2 at f13overflow.agni:2:14",
            cancellationToken);

    [Test]
    private static Task A_dotnet_failure_without_a_result_stops_the_program_after_the_wait(CancellationToken cancellationToken) =>
        AsyncKit.StopsAsync(
            "dotnetstop",
            "foreign \"System.Threading.Tasks.Task\" {\n    async fn Delay(milliseconds: Int)\n}\n\nasync fn main() {\n    await Delay(1)\n    print(\"one\")\n    await Delay(-2)\n    print(\"never\")\n}\n",
            "one\n",
            "Agni stopped the program: a .NET method failed in System.Threading.Tasks.Task.Delay (System.ArgumentOutOfRangeException) at f13dotnetstop.agni:8:11",
            cancellationToken);

    [Test]
    private static Task Every_kind_of_value_comes_back_from_an_await(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync(
            "kinds",
            "record Point {\n    x: Int\n    y: Int\n}\n\n"
            + "async fn whole() -> Int {\n    return -7\n}\n\nasync fn real() -> Float {\n    return 2.5\n}\n\n"
            + "async fn truth() -> Bool {\n    return true\n}\n\nasync fn small() -> Byte {\n    return 200\n}\n\n"
            + "async fn words() -> Text {\n    return \"tea\"\n}\n\nasync fn point() -> Point {\n    return Point(x: 1, y: 2)\n}\n\n"
            + "async fn maybe() -> Text? {\n    return Some(\"x\")\n}\n\n"
            + "async fn main() {\n    print(\"{await whole()} {await real()} {await truth()} {await small()} {await words()}\")\n"
            + "    let p = await point()\n    print(\"{p} {p.x + p.y} {await maybe()}\")\n}\n",
            "-7 2.5 true 200 tea\nPoint(x: 1, y: 2) 3 Some(\"x\")\n",
            cancellationToken);

    [Test]
    private static Task Arguments_are_worked_out_left_to_right_around_an_await(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync(
            "order",
            "fn note(n: Int) -> Int {\n    print(\"note {n}\")\n    return n\n}\n\n"
            + "async fn later(n: Int) -> Int {\n    print(\"later {n}\")\n    return n\n}\n\n"
            + "fn add(a: Int, b: Int, c: Int) -> Int {\n    return a + b + c\n}\n\n"
            + "async fn main() {\n    let sum = add(note(1), await later(2), note(3))\n    print(\"sum {sum}\")\n"
            + "    var bump = 10\n    bump += await later(5)\n    print(\"bump {bump}\")\n}\n",
            "note 1\nlater 2\nnote 3\nsum 6\nlater 5\nbump 15\n",
            cancellationToken);

    [Test]
    private static Task A_failure_from_an_async_function_that_gives_nothing_is_passed_on(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync(
            "savechain",
            AsyncKit.Save
            + "async fn save_both(first: Bool, second: Bool) -> Result<Nothing, Text> {\n    await save(first)?\n    print(\"first saved\")\n    await save(second)?\n    return Ok()\n}\n\n"
            + "async fn main() {\n    print(\"{await save_both(true, true)}\")\n    print(\"{await save_both(true, false)}\")\n    print(\"{await save_both(false, true)}\")\n}\n",
            "first saved\nOk()\nfirst saved\nErr(\"disk full\")\nErr(\"disk full\")\n",
            cancellationToken);

    [Test]
    private static Task An_await_inside_a_match_arm_and_a_value_if_runs_only_on_its_branch(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync(
            "branches",
            "async fn heavy(n: Int) -> Int {\n    print(\"heavy {n}\")\n    return n * 100\n}\n\n"
            + "async fn pick(n: Int) -> Int {\n    return match n {\n        0 => await heavy(1)\n        1 => {\n            let h = await heavy(2)\n            h + 1\n        }\n        else => 0\n    }\n}\n\n"
            + "async fn main() {\n    print(\"{await pick(0)} {await pick(1)} {await pick(5)}\")\n}\n",
            "heavy 1\nheavy 2\n100 201 0\n",
            cancellationToken);

    [Test]
    private static Task Recursion_through_an_async_function_works(CancellationToken cancellationToken) =>
        AsyncKit.RunsAsync(
            "recursion",
            "async fn count_down(n: Int) -> Int {\n    if n == 0 {\n        return 0\n    }\n\n    return 1 + await count_down(n - 1)\n}\n\n"
            + "async fn main() {\n    print(\"{await count_down(50)}\")\n}\n",
            "50\n",
            cancellationToken);
}
