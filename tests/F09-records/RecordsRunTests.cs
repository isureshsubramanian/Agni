using Agni.Core;
using Agni.Tests.Functions;
using Agni.Runtime;
using Agni.TestRunner;

namespace Agni.Tests.Records;

internal static class RecordsRunTests
{
    [Test(Smoke = true)]
    private static async Task Record_and_choice_samples_run_the_same_both_ways(CancellationToken cancellationToken)
    {
        (string Label, string Output)[] rows =
        [
            (
                "order",
                "Line(name: \"tea\", cents: 250) Line(name: \"tea\", cents: 300)\ntea 250 750\nfalse true true\n"),
            (
                "shapes",
                "Rect(width: 2.0, height: 3.0) 6.0 rectangle\nCircle(radius: 1.0) 3.0 square\nDot 0.0 dot true false\n"),
            (
                "nested",
                "Order(item: \"say \\\"hi\\\"\", answer: Failed(problem: NotFound(name: \"tea\")))\n"
                + "free, costs 5, no tea\nno name given, too big\nnone one minus one many\ntrue false\nyes\n"),
        ];
        foreach (var row in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await RecordsKit.SampleRunsAsync(row.Label, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Records_preserve_copies_and_compare_and_print_their_fields(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            (
                "nestedset",
                "record Point {\n    x: Int\n    y: Int\n}\n\nrecord Box {\n    corner: Point\n    label: Text\n}\n\n"
                + "fn main() {\n    let first = Box(corner: Point(x: 1, y: 2), label: \"a\")\n    var second = first\n"
                + "    second.corner.x = 10\n    second.corner.y *= 3\n    second.label = \"{second.label}b\"\n    print(\"{first}\")\n    print(\"{second}\")\n}\n",
                "Box(corner: Point(x: 1, y: 2), label: \"a\")\nBox(corner: Point(x: 10, y: 6), label: \"ab\")\n"),
            (
                "passcopy",
                "record Counter {\n    count: Int\n}\n\nfn bump(counter: Counter) -> Counter {\n    var changed = counter\n    changed.count += 1\n    return changed\n}\n\n"
                + "fn main() {\n    let start = Counter(count: 1)\n    let next = bump(start)\n    print(\"{start.count} {next.count}\")\n}\n",
                "1 2\n"),
            (
                "equality",
                "record Reading {\n    amount: Float\n    unit: Text\n}\n\nchoice Light {\n    Red\n    Green\n}\n\n"
                + "fn main() {\n    let nan = 0.0 / 0.0\n    let a = Reading(amount: nan, unit: \"C\")\n    let b = Reading(amount: 1.5, unit: \"C\")\n"
                + "    print(\"{a == a} {b == Reading(amount: 1.5, unit: \"C\")} {b == Reading(amount: 1.5, unit: \"F\")}\")\n"
                + "    print(\"{Red == Red} {Red == Green} {Red != Green}\")\n}\n",
                "false true false\ntrue false true\n"),
            (
                "quoted",
                "record Note {\n    text: Text\n    flag: Bool\n}\n\nfn main() {\n"
                + "    let note = Note(text: \"tab\\there \\{x\\} \\\\ end\\n\", flag: true)\n    print(\"{note}\")\n}\n",
                "Note(text: \"tab\\there \\{x\\} \\\\ end\\n\", flag: true)\n"),
        ];
        (string Label, string Source, string Output)[] compiledOnly =
        [
            (
                "deepchain",
                "record Node {\n    n: Int\n    next: Node?\n}\n\nfn build(k: Int) -> Node {\n    var node = Node(n: 0, next: None)\n"
                + "    for i in 1..k {\n        node = Node(n: i % 10, next: Some(node))\n    }\n    return node\n}\n\n"
                + "fn main() {\n    let a = build(100000)\n    let b = build(100000)\n    let c = build(99999)\n"
                + "    print(\"{a == b} {a == c}\")\n    let text = \"{a}\"\n    print(\"{text.length}\")\n    print(\"{build(2)}\")\n}\n",
                "true false\n2399998\nNode(n: 1, next: Some(Node(n: 0, next: None)))\n"),
            (
                "deepgeneric",
                "record Link<T> {\n    v: T\n    next: Link<T>?\n}\n\nfn build(k: Int) -> Link<Text> {\n    var node = Link(v: \"a\", next: None)\n"
                + "    for i in 1..k {\n        node = Link(v: \"b\", next: Some(node))\n    }\n    return node\n}\n\n"
                + "fn main() {\n    let a = build(100000)\n    let b = build(100000)\n    print(\"{a == b}\")\n    let t = \"{a}\"\n    print(\"{t.length}\")\n"
                + "    print(\"{build(2)}\")\n    let l = [a, b]\n    let m = [b, a]\n    print(\"{same_items(l, m)}\")\n}\n",
                "true\n2599998\nLink(v: \"b\", next: Some(Link(v: \"a\", next: None)))\ntrue\n"),
            (
                "genericshow",
                "record Box<T> {\n    item: T\n}\n\nfn show<T>(b: Box<T>) -> Text {\n    return \"{b}\"\n}\n\n"
                + "fn main() {\n    print(show(Box(item: \"a\")))\n    print(show(Box(item: [1, 2])))\n}\n",
                "Box(item: \"a\")\nBox(item: [1, 2])\n"),
            (
                "genericoption",
                """
                record Box<T> {
                    item: T?
                }

                fn main() {
                    let whole = Box(item: Some(1))
                    let words = Box(item: Some("one"))
                    print("{whole} {words} {whole == Box(item: Some(1))}")
                }
                """,
                "Box(item: Some(1)) Box(item: Some(\"one\")) true\n"),
            (
                "deepcap",
                "record Node {\n    n: Int\n    next: Node?\n}\n\nfn build(k: Int) -> Node {\n    var node = Node(n: 0, next: None)\n"
                + "    for i in 1..k {\n        node = Node(n: i % 10, next: Some(node))\n    }\n    return node\n}\n\n"
                + "fn main() {\n    let a = build(2500000)\n    let b = build(2500000)\n    print(\"{a == b}\")\n}\n",
                "true\n"),
            (
                "deepdag",
                "record Dag {\n    n: Int\n    left: Dag?\n    right: Dag?\n}\n\n"
                + "fn build(k: Int, last: Int) -> Dag {\n    var node = Dag(n: 0, left: None, right: None)\n"
                + "    for i in 1..k {\n        node = Dag(n: i, left: Some(node), right: Some(node))\n    }\n"
                + "    return Dag(n: last, left: Some(node), right: None)\n}\n\n"
                + "fn main() {\n    let a = build(40, 1)\n    let b = build(40, 1)\n    let c = build(40, 2)\n"
                + "    print(\"{a == b} {a == c}\")\n    let seen = [a, c]\n    print(\"{seen.contains(b)}\")\n}\n",
                "true false\ntrue\n"),
            (
                "bigset",
                "fn same<T: Equal>(a: T, b: T) -> Bool {\n    return a == b\n}\n\n"
                + "fn numbers(from: Int) -> List<Int> {\n    var xs: List<Int> = []\n    for i in 0..200000 {\n        mut xs.push((i + from) % 200000)\n    }\n    return xs\n}\n\n"
                + "fn main() {\n    let a = Set(numbers(0))\n    let b = Set(numbers(7))\n    var c = Set(numbers(0))\n    mut c.remove(5)\n    mut c.add(200001)\n"
                + "    print(\"{same(a, b)} {same(a, c)}\")\n}\n",
                "true false\n"),
        ];
        foreach (var row in rows.Concat(compiledOnly))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (compiledOnly.Contains(row))
                {
                    using CodeGenKit kit = CodeGenKit.Open("rec" + row.Label);
                    ProcessResult run = await kit.CompileAndRunAsync(row.Source, "rec" + row.Label + ".agni", cancellationToken).ConfigureAwait(false);
                    if (row.Output.StartsWith(ProgramStop.Prefix, StringComparison.Ordinal))
                    {
                        Check.Equal(row.Output, run.Error, "the stop of the compiled program");
                        Check.Equal(ProgramStop.ExitCode, run.ExitCode, "compiled exit code");
                        continue;
                    }

                    Check.Equal(row.Output, run.Output, "what the compiled program printed");
                    Check.Equal(0, run.ExitCode, "compiled exit code. " + run.Error);
                    continue;
                }

                await RecordsKit.RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
            }
            catch (CheckFailedException exception)
            {
                throw new CheckFailedException($"{row.Label}: {exception.Message}", exception);
            }
        }
    }

    [Test]
    private static async Task Match_arms_control_execution(CancellationToken cancellationToken)
    {
        (string Label, string Source, string Output)[] rows =
        [
            (
                "armsreturn",
                "choice Light {\n    Red\n    Amber\n    Green\n}\n\nfn wait(light: Light) -> Int {\n    match light {\n        Red => return 30\n"
                + "        Amber => {\n            return 5\n        }\n        else => return 0\n    }\n}\n\n"
                + "fn main() {\n    print(\"{wait(Red)} {wait(Amber)} {wait(Green)}\")\n}\n",
                "30 5 0\n"),
            (
                "bytepatterns",
                """
                fn classify(n: Byte) -> Int {
                    return match n {
                        0 => 1
                        255 => 2
                        else => 3
                    }
                }

                fn main() {
                    print("{classify(0)} {classify(255)} {classify(1)}")
                }
                """,
                "1 2 3\n"),
            (
                "firstarm",
                "fn main() {\n    var i = 0\n    while i < 4 {\n        match i {\n            0 => print(\"zero\")\n            1 => {\n                print(\"one\")\n            }\n"
                + "            n => print(\"other {n}\")\n        }\n        i += 1\n    }\n    let word = \"b\"\n    let size = match word {\n"
                + "        \"a\" => 1\n        \"b\" => 2\n        else => 3\n    }\n    print(\"{size}\")\n}\n",
                "zero\none\nother 2\nother 3\n2\n"),
        ];
        foreach (var row in rows)
        {
            await RecordsKit.RunsAsync(row.Label, row.Source, row.Output, cancellationToken).ConfigureAwait(false);
        }
    }

    [Test]
    private static async Task Interpreter_values_and_core_form_show_cases_and_fields(CancellationToken cancellationToken)
    {
        string source = await RecordsKit.SampleAsync("shapes", cancellationToken).ConfigureAwait(false);
        CoreProgram program = CoreKit.Lower(source);
        Check.Equal(1, program.DataTypes.Count, "one data type");
        Check.Equal("choice Shape\n  case Circle(radius: Float)\n  case Rect(width: Float, height: Float)\n  case Dot()\n", CorePrinter.Print(program.DataTypes[0]), "printed type");
        string area = CoreKit.Printed(program, "area");
        Check.True(area.Contains("(is Circle", StringComparison.Ordinal), "area tests the case:\n" + area);
        Check.True(area.Contains("(field Rect.1", StringComparison.Ordinal), "area reads a field:\n" + area);
        Check.True(program.FindFunction("$equals$Shape") is not null, "an equality helper is made");
        Check.True(program.FindFunction("$text$Shape") is not null, "a text helper is made");
    }
}
