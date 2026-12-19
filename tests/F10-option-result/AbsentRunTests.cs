using Agni.Core;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Tests.Foreign;
using Agni.Tests.Foundation;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.OptionResult;

internal static class AbsentRunTests
{
    private const string Find = "fn find(name: Text) -> Int? {\n    if name == \"tea\" {\n        return Some(3)\n    }\n    return None\n}\n\n";

    [Test(Smoke = true)]
    private static Task Absent_values_are_made_matched_passed_on_and_printed_the_same_both_ways(CancellationToken cancellationToken) =>
        AbsentKit.SampleRunsAsync(
            "absent-lookup",
            "tea costs 250\ngift is free\nnothing\nSome(500) None None\nSome(Item(name: \"gift\", cents: None))\nNone true true true\n501\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task Failures_are_passed_on_with_a_question_mark_the_same_both_ways(CancellationToken cancellationToken) =>
        AbsentKit.SampleRunsAsync(
            "result-chain",
            "hello ann and bo\na name is empty\na name is longer than 8\nErr(Empty) Ok() Err(\"log is full\")\nnot logged: log is full\ntrue true\n",
            cancellationToken);

    [Test(Smoke = true)]
    private static Task A_dotnet_error_arrives_as_a_failure_value(CancellationToken cancellationToken) =>
        AbsentKit.SampleRunsAsync(
            "foreign-failure",
            "Ok(5)\na .NET method failed in System.Math.Abs (System.OverflowException)\n"
            + "could not read: a .NET method failed in System.IO.File.ReadAllText (System.IO.DirectoryNotFoundException)\nnot set\n",
            cancellationToken);

    [Test]
    private static Task Unwrapping_an_absent_value_stops_the_program_at_the_unwrap(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "f10unwrap",
            Find + "fn main() {\n    print(\"{find(\"tea\").unwrap()}\")\n    let n = find(\"milk\").unwrap()\n    print(\"never {n}\")\n}\n",
            "3\n",
            ProgramStop.ExitCode,
            "Agni stopped the program: unwrapped an absent value at f10unwrap.agni:10:26",
            cancellationToken);

    [Test]
    private static Task Unwrapping_a_failure_stops_the_program_and_prints_the_failure(CancellationToken cancellationToken) =>
        BehaviourKit.SameAsInterpreterAsync(
            "f10unwrapfail",
            "fn parse(text: Text) -> Result<Int, Text> {\n    if text == \"1\" {\n        return Ok(1)\n    }\n    return Err(\"not a number: {text}\")\n}\n\n"
            + "fn main() {\n    print(\"{parse(\"1\").unwrap()}\")\n    let n = parse(\"x\").unwrap()\n    print(\"never {n}\")\n}\n",
            "1\n",
            ProgramStop.ExitCode,
            "Agni stopped the program: unwrapped a failure: not a number: x at f10unwrapfail.agni:10:24",
            cancellationToken);

    [Test]
    private static Task Absent_values_pass_through_arguments_fields_and_branches(CancellationToken cancellationToken) =>
        AbsentKit.RunsAsync(
            "hints",
            "record Slot {\n    label: Text\n    taken: Int?\n}\n\n"
            + "fn pick(wanted: Bool) -> Int? {\n    return if wanted { Some(1) } else { None }\n}\n\n"
            + "fn show(slot: Slot) -> Text {\n    return match slot.taken {\n        Some(n) => \"{slot.label} by {n}\"\n        None => \"{slot.label} free\"\n    }\n}\n\n"
            + "fn main() {\n    var slot = Slot(label: \"a\", taken: None)\n    print(show(slot))\n    slot.taken = Some(7)\n    print(show(slot))\n"
            + "    slot.taken = pick(false)\n    print(\"{slot} {pick(true)}\")\n    print(show(Slot(label: \"b\", taken: pick(true))))\n}\n",
            "a free\na by 7\nSlot(label: \"a\", taken: None) Some(1)\nb by 1\n",
            cancellationToken);

    [Test]
    private static Task A_value_function_can_give_back_a_match_on_a_result(CancellationToken cancellationToken) =>
        AbsentKit.RunsAsync(
            "lastline",
            "fn half(n: Int) -> Result<Int, Text> {\n    if n % 2 == 1 {\n        return Err(\"{n} is odd\")\n    }\n    return Ok(n / 2)\n}\n\n"
            + "fn quarter(n: Int) -> Result<Int, Text> {\n    let h = half(n)?\n    return half(h)\n}\n\n"
            + "fn say(n: Int) -> Text {\n    return match quarter(n) {\n        Ok(q) => \"{q}\"\n        Err(why) => why\n    }\n}\n\n"
            + "fn main() {\n    print(\"{say(8)} {say(6)} {say(5)}\")\n}\n",
            "2 3 is odd 5 is odd\n",
            cancellationToken);

    [Test]
    private static Task An_absent_value_passes_out_of_a_function_that_may_give_nothing(CancellationToken cancellationToken) =>
        AbsentKit.RunsAsync(
            "passabsent",
            Find + "fn twice(name: Text) -> Int? {\n    let n = find(name)?\n    return Some(n * 2)\n}\n\n"
            + "fn main() {\n    print(\"{twice(\"tea\")} {twice(\"milk\")}\")\n}\n",
            "Some(6) None\n",
            cancellationToken);

    [Test]
    private static async Task A_failure_from_a_method_that_gives_nothing_is_a_value(CancellationToken cancellationToken)
    {
        string folder = Repo.NewTempFolder("f10write");
        string good = BindingKit.Quoted(Path.Combine(folder, "note.txt"));
        string bad = BindingKit.Quoted(Path.Combine(folder, "missing", "note.txt"));
        string text = "foreign \"System.IO.File\" {\n    fn WriteAllText(path: Text, contents: Text) -> Result<Nothing, ForeignError>\n}\n\n"
            + "fn save_both(first: Text, second: Text) -> Result<Nothing, ForeignError> {\n    WriteAllText(first, \"hi\")?\n    WriteAllText(second, \"hi\")?\n    return Ok()\n}\n\n"
            + $"fn main() {{\n    print(\"{{save_both(\"{good}\", \"{good}\")}}\")\n    match save_both(\"{good}\", \"{bad}\") {{\n        Ok() => print(\"saved\")\n        Err(problem) => print(\"{{problem}}\")\n    }}\n}}\n";
        await BindingKit.SameEverywhereAsync(
            "f10write",
            text,
            "Ok()\na .NET method failed in System.IO.File.WriteAllText (System.IO.DirectoryNotFoundException)\n",
            0,
            null,
            cancellationToken).ConfigureAwait(false);
    }

    [Test]
    private static Task A_result_that_may_be_absent_gives_both_layers(CancellationToken cancellationToken) =>
        BindingKit.SameEverywhereAsync(
            "f10envresult",
            "foreign \"System.Environment\" {\n    fn GetEnvironmentVariable(name: Text) -> Result<Text?, ForeignError>\n}\n\n"
            + "fn main() {\n    match GetEnvironmentVariable(\"AGNI_SURELY_NOT_SET_F10\") {\n        Ok(Some(found)) => print(found)\n        Ok(None) => print(\"not set\")\n        Err(problem) => print(\"{problem}\")\n    }\n"
            + "    print(\"{GetEnvironmentVariable(\"AGNI_SURELY_NOT_SET_F10\")}\")\n}\n",
            "not set\nOk(None)\n",
            0,
            null,
            cancellationToken);

    [Test]
    private static async Task The_core_form_spells_out_the_question_mark(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CheckedFile file = CheckerKit.CheckText(Find + "fn twice(name: Text) -> Int? {\n    let n = find(name)?\n    return Some(n * 2)\n}\n");
        CheckerKit.Accepted(file);
        string printed = CoreKit.Printed(CoreLowering.Lower(file), "twice");
        Check.Contains("set $t1 = (call find name)\n  if (is None $t1)\n    return (make Option$Int.None)\n  set n = (field Some.0 $t1)\n", printed);
    }
}
