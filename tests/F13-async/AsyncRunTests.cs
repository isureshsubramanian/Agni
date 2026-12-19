using Agni.TestRunner;

namespace Agni.Tests.Async;

internal static class AsyncRunTests
{
    [Test(Smoke = true)]
    private static async Task Async_samples_run_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Name, string Output)[] cases =
        [
            ("async-sequence",
                "step a\nstep b\na 2 b 4\nhello!\nstep c\ntotal 25\nlabel 1\nstep d\nn1 4\nasked true\nasked false\nasked false\n"
                + "step loop\nstep loop\nstep loop\nstep loop\ncount 3\nlap 0!\nlap 1!\nasked true\nstep yes\nkind 10\n"),
            ("async-failures",
                "first ok: 250\ntotal 500\nfirst ok: 250\nno price for milk\ntoo big: 900\nSome(6) None\nErr(Missing(name: \"bread\"))\n"),
            ("async-dotnet",
                "waited 20 ms\nOk()\ncould not wait: a .NET method failed in System.Threading.Tasks.Task.Delay (System.ArgumentOutOfRangeException)\n"),
            ("async-record", "3 items, 480 cents\n480\n"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => AsyncKit.SampleRunsAsync(row.Name, row.Output, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Async_control_flow_runs_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("plainmain", "async fn main() {\n    print(\"hi\")\n}\n", "hi\n"),
            ("order",
                "fn note(n: Int) -> Int {\n    print(\"note {n}\")\n    return n\n}\n\n"
                + "async fn later(n: Int) -> Int {\n    print(\"later {n}\")\n    return n\n}\n\n"
                + "fn add(a: Int, b: Int, c: Int) -> Int {\n    return a + b + c\n}\n\n"
                + "async fn main() {\n    let sum = add(note(1), await later(2), note(3))\n    print(\"sum {sum}\")\n"
                + "    var bump = 10\n    bump += await later(5)\n    print(\"bump {bump}\")\n}\n",
                "note 1\nlater 2\nnote 3\nsum 6\nlater 5\nbump 15\n"),
            ("branches",
                "async fn heavy(n: Int) -> Int {\n    print(\"heavy {n}\")\n    return n * 100\n}\n\n"
                + "async fn pick(n: Int) -> Int {\n    return match n {\n        0 => await heavy(1)\n        1 => {\n            let h = await heavy(2)\n            h + 1\n        }\n        else => 0\n    }\n}\n\n"
                + "async fn main() {\n    print(\"{await pick(0)} {await pick(1)} {await pick(5)}\")\n}\n",
                "heavy 1\nheavy 2\n100 201 0\n"),
            ("recursion",
                "async fn count_down(n: Int) -> Int {\n    if n == 0 {\n        return 0\n    }\n\n    return 1 + await count_down(n - 1)\n}\n\n"
                + "async fn main() {\n    print(\"{await count_down(50)}\")\n}\n",
                "50\n"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => AsyncKit.RunsAsync(row.Name, row.Source, row.Output, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Async_stops_are_reported_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output, string Stop)[] cases =
        [
            ("overflow",
                "async fn grow(n: Int) -> Int {\n    return n * 2\n}\n\nasync fn main() {\n    let a = await grow(3)\n    print(\"{a}\")\n    let b = await grow(9223372036854775807)\n    print(\"never {b}\")\n}\n",
                "6\n",
                "Agni stopped the program: whole-number overflow in 9223372036854775807 * 2 at f13overflow.agni:2:14"),
            ("dotnetstop",
                "foreign \"System.Threading.Tasks.Task\" {\n    async fn Delay(milliseconds: Int)\n}\n\nasync fn main() {\n    await Delay(1)\n    print(\"one\")\n    await Delay(-2)\n    print(\"never\")\n}\n",
                "one\n",
                "Agni stopped the program: a .NET method failed in System.Threading.Tasks.Task.Delay (System.ArgumentOutOfRangeException) at f13dotnetstop.agni:8:11"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => AsyncKit.StopsAsync(row.Name, row.Source, row.Output, row.Stop, token), cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Async_results_are_propagated_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Name, string Source, string Output)[] cases =
        [
            ("kinds",
                "record Point {\n    x: Int\n    y: Int\n}\n\n"
                + "async fn whole() -> Int {\n    return -7\n}\n\nasync fn real() -> Float {\n    return 2.5\n}\n\n"
                + "async fn truth() -> Bool {\n    return true\n}\n\nasync fn small() -> Byte {\n    return 200\n}\n\n"
                + "async fn words() -> Text {\n    return \"tea\"\n}\n\nasync fn point() -> Point {\n    return Point(x: 1, y: 2)\n}\n\n"
                + "async fn maybe() -> Text? {\n    return Some(\"x\")\n}\n\n"
                + "async fn main() {\n    print(\"{await whole()} {await real()} {await truth()} {await small()} {await words()}\")\n"
                + "    let p = await point()\n    print(\"{p} {p.x + p.y} {await maybe()}\")\n}\n",
                "-7 2.5 true 200 tea\nPoint(x: 1, y: 2) 3 Some(\"x\")\n"),
            ("savechain",
                AsyncKit.Save
                + "async fn save_both(first: Bool, second: Bool) -> Result<Nothing, Text> {\n    await save(first)?\n    print(\"first saved\")\n    await save(second)?\n    return Ok()\n}\n\n"
                + "async fn main() {\n    print(\"{await save_both(true, true)}\")\n    print(\"{await save_both(true, false)}\")\n    print(\"{await save_both(false, true)}\")\n}\n",
                "first saved\nOk()\nfirst saved\nErr(\"disk full\")\nErr(\"disk full\")\n"),
        ];

        foreach (var row in cases)
        {
            await TestRows.RunAsync(row.Name, token => AsyncKit.RunsAsync(row.Name, row.Source, row.Output, token), cancellationToken).ConfigureAwait(false);
        }
    }
}
