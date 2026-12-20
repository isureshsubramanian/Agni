using Agni.Core;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.OptionResult;

internal static class OwnerDecision316Tests
{
    private const string Mixed =
        "type Pos = Int where value > 0\n\n"
        + "fn plain(o: Int?) -> Int {\n    match o {\n        Some(q) => return q\n        None => return 0\n    }\n}\n\n"
        + "fn inv(o: Pos?) -> Int {\n    match o {\n        Some(q) => return 100 / q\n        None => return 0\n    }\n}\n\n"
        + "fn wrap(p: Pos) -> Pos? {\n    return Some(p)\n}\n\n"
        + "fn either(flag: Bool, p: Pos) -> Int? {\n    let a: Pos? = Some(p)\n    let b: Int? = Some(0)\n    return if flag { a } else { b }\n}\n\n"
        + "fn main() {\n    let a: Pos? = wrap(5)\n    let b: Int? = Some(5)\n"
        + "    print(\"{plain(b)} {inv(a)} {a == Some(5)} {a} {either(true, 2)} {either(false, 2)}\")\n"
        + "    let xs: List<Pos?> = [Some(2), None]\n    print(\"{xs} {inv(xs[0])} {xs == [Some(2), None]}\")\n"
        + "    let m: Map<Text, Pos> = [\"a\": 3]\n    print(\"{m.get(\"a\")} {m == [\"a\": 3]} {m}\")\n"
        + "    let r: Result<Pos, Text> = Ok(4)\n    let s: Result<Int, Text> = Err(\"no\")\n    print(\"{r} {s} {r == Ok(4)}\")\n}\n";

    [Test]
    private static async Task Optional_and_result_of_a_range_type_get_their_own_internal_type(CancellationToken cancellationToken)
    {
        await Task.Yield();
        CoreProgram program = CoreKit.Lower(Mixed);
        CoreDataType ranged = program.FindDataType("Option$Pos") ?? throw new InvalidOperationException("Option$Pos is missing");
        CoreDataType plain = program.FindDataType("Option$Int") ?? throw new InvalidOperationException("Option$Int is missing");
        Check.Equal("Pos", ranged.Cases[0].Fields[0].RangeType, "the value inside Some of Pos? keeps the rule of Pos");
        Check.Equal<string?>(null, plain.Cases[0].Fields[0].RangeType, "the value inside Some of Int? has no rule");
        Check.True(program.FindDataType("Result$Pos$Text") is not null, "Result<Pos, Text> has its own internal type");
        Check.Equal(CoreType.IntType, ranged.TypeArguments[0], "Pos? still holds a plain Int, so .NET sees AgniOption<long>");
    }

    [Test]
    private static Task Range_and_plain_optionals_are_made_matched_compared_and_printed_the_same_both_ways(CancellationToken cancellationToken) =>
        AbsentKit.RunsAsync(
            "d316",
            Mixed,
            "5 20 true Some(5) Some(2) Some(0)\n[Some(2), None] 50 true\nSome(3) true [\"a\": 3]\nOk(4) Err(\"no\") true\n",
            cancellationToken);
}
