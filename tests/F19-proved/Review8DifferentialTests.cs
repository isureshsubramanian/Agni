using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Agni.Core;
using Agni.Obligations;
using Agni.Tests.Functions;
using Agni.TestRunner;

namespace Agni.Tests.Proved;

internal static partial class Review8DifferentialTests
{
    private const string Helpers =
        "record Acct {\n    bal: Int\n}\n\n"
        + "fn take(owned a: Acct, n: Int) -> Int\n    ensures result == a.bal\n{\n    a.bal = n\n    return a.bal\n}\n\n"
        + "fn tick(mut k: Int) -> Bool\n    ensures result\n{\n    k = k + 1\n    return true\n}\n\n"
        + "fn bump(mut k: Int, n: Int)\n    ensures k == n\n{\n    k = n\n}\n\n"
        + "fn ident(x: Int) -> Int\n    ensures result == x\n{\n    return x\n}\n\n"
        + "fn half(x: Int) -> Int {\n    return x / 2\n}\n\n"
        + "fn twice(g: fn(Int) -> Int, v: Int) -> Int {\n    return g(g(v))\n}\n\n"
        + "type Small = Int where value >= -1000 and value <= 1000\n\n"
        + "fn inc(mut k: Int)\n    requires k > -1000000 and k < 1000000\n    ensures k == old(k) + 1\n{\n    k = k + 1\n}\n\n"
        + "fn pos(x: Int) -> Int\n    requires x >= 0\n    ensures result == x\n{\n    return x\n}\n\n"
        + "fn above(x: Int) -> Int\n    ensures result > x\n{\n    return x + 1\n}\n\n"
        + "fn guarded(a: Int, n: Int) -> Int\n    requires forall j in 0..n: above(a) > j\n{\n    return a + 1\n}\n\n"
        + "fn spread(xs: List<Int>) -> Int\n    requires forall x in xs: x > -3 and x < 1000\n{\n    return xs.length\n}\n\n"
        + "fn some_up(xs: List<Int>) -> Int\n    requires exists x in xs: x > 1\n{\n    return xs.length\n}\n\n";

    private const string Big = "9_223_372_036_854_774_000";

    private static readonly long[] Edges =
    [
        long.MinValue, long.MinValue + 1, -(1L << 62), -3_037_000_500, -1000, -2, -1, 0, 1, 2, 9, 1000, 3_037_000_499, 3_037_000_500, 1L << 62, long.MaxValue - 1, long.MaxValue,
    ];

    private static readonly (string Low, string High)[] ProductRanges =
    [
        ("-3_037_000_499", "3_037_000_499"),
        ("-3_037_000_500", "3_037_000_500"),
        ("0", "3_037_000_500"),
        ("-1000", "7"),
        ("-9", "-2"),
        ("-2", "2"),
        ("5", "5"),
        ("-4_611_686_018_427_387_904", "4_611_686_018_427_387_904"),
        ("-4_611_686_018_427_387_904", "4_611_686_018_427_387_903"),
    ];

    [Test(FullGate = true)]
    private static async Task Every_proved_safe_operation_never_stops_on_edge_inputs(CancellationToken cancellationToken)
    {
        var random = new Random(8);
        int provedSites = 0;
        int provedProducts = 0;
        int productStops = 0;
        int runs = 0;
        int programs = 60;
        for (int n = 0; n < programs; n++)
        {
            var generator = new Generator(random);
            string source = Helpers + generator.Function() + generator.TestBlock();
            CoreProgram program = CoreKit.Lower(source, "diff.agni");
            VerificationReport report = Verifier.Verify(program, cancellationToken);
            var proved = new HashSet<string>(
                report.Overflows.Where(static o => o.Proved).Select(o => Verifier.Where(program, o.Operation.Span)),
                StringComparer.Ordinal);
            var promises = new HashSet<string>(
                report.Promises.Where(static p => p.Proved).Select(static p => p.Function + "|" + p.Promise.Text),
                StringComparer.Ordinal);
            provedSites += proved.Count;
            provedProducts += report.Overflows.Count(static o => o.Proved && o.Operation.Operation == CoreOperation.MultiplyInt);
            CoreRunResult test = await CoreInterpreter.RunTestAsync(program, "t", TextWriter.Null, new CoreRunLimits { StepBudget = 20_000 }, cancellationToken).ConfigureAwait(false);
            CheckStop(test, proved, promises, "test t", source);
            foreach (long a in Edges)
            {
                foreach (long b in Edges)
                {
                    if (generator.SmallB && (b < -1000 || b > 1000))
                    {
                        continue;
                    }

                    runs++;
                    CoreRunResult run = await CoreInterpreter.CallAsync(
                        program,
                        "f",
                        [a, b],
                        TextWriter.Null,
                        new CoreRunLimits { StepBudget = 20_000 },
                        cancellationToken).ConfigureAwait(false);
                    CheckStop(run, proved, promises, $"f({a}, {b})", source);
                    productStops += run.StopMessage is { } stop && ProductOverflow().IsMatch(stop) ? 1 : 0;
                }
            }
        }

        Check.True(provedSites >= 50, $"the programs have proved-safe operations to test ({provedSites} in {programs} programs, {runs} runs)");
        Check.True(provedProducts >= 10 && productStops >= 1, $"products of bounded values are proved ({provedProducts}) and edge inputs make unproved products overflow ({productStops} stops)");
    }

    private static void CheckStop(CoreRunResult run, HashSet<string> proved, HashSet<string> promises, string what, string source)
    {
        if (run.Outcome == CoreRunOutcome.Finished || run.StopMessage is not { } message)
        {
            return;
        }

        Match overflow = OverflowAt().Match(message);
        string where = overflow.Success ? "line " + overflow.Groups[1].Value + ", column " + overflow.Groups[2].Value : string.Empty;
        Check.True(!proved.Contains(where), $"{what} stops at a proved-safe operation: {message}\n{source}");
        Match broke = BrokePromise().Match(message);
        Check.True(
            !broke.Success || !promises.Contains(broke.Groups[1].Value + "|" + broke.Groups[2].Value),
            $"{what} breaks a proved promise: {message}\n{source}");
        Match caller = BrokeRequires().Match(message);
        Check.True(
            !caller.Success || !promises.Contains(caller.Groups[2].Value + "|" + caller.Groups[1].Value),
            $"{what} breaks a proved requires: {message}\n{source}");
    }

    [GeneratedRegex(@"(?:whole-number overflow|division by zero) in .* at diff\.agni:(\d+):(\d+)")]
    private static partial Regex OverflowAt();

    [GeneratedRegex(@"whole-number overflow in -?\d+ \* -?\d+ at diff\.agni")]
    private static partial Regex ProductOverflow();

    [GeneratedRegex(@"stopped the program: (\S+) broke its promise (.*) at diff\.agni")]
    private static partial Regex BrokePromise();

    [GeneratedRegex(@"the caller broke the promise (requires .*) of (\S+) at diff\.agni")]
    private static partial Regex BrokeRequires();

    private sealed class Generator
    {
        private readonly Random random;

        private readonly StringBuilder text = new();

        private readonly List<string> values = ["a", "b"];

        private readonly List<string> made = [];

        private int counter;

        public Generator(Random random)
        {
            this.random = random;
        }

        public bool SmallB { get; private set; }

        public string TestBlock()
        {
            string x = ((string[])["-1", "0", "5"])[random.Next(3)];
            string k = ((string[])["5", "999_999", "1_000_000"])[random.Next(3)];
            return $"\ntest \"t\" {{\n    assert pos({x}) == {x}\n    var k = {k}\n    inc(mut k)\n    assert k == {k} + 1\n}}\n";
        }

        public string Function()
        {
            SmallB = random.Next(2) == 0;
            text.Append(SmallB ? "fn f(a: Int, b: Small) -> Int {\n" : "fn f(a: Int, b: Int) -> Int {\n");
            int size = random.Next(2, 6);
            for (int i = 0; i < size; i++)
            {
                Statement();
                values.AddRange(made);
                made.Clear();
            }

            text.Append("    return ").Append(Sum()).Append('\n').Append("}\n");
            return text.ToString();
        }

        private string Pick() => values[random.Next(values.Count)];

        private string Small() => random.Next(-3, 4).ToString(CultureInfo.InvariantCulture);

        private string Sum() => random.Next(3) switch
        {
            0 => Pick() + " + " + Small(),
            1 => Pick() + " - " + Pick(),
            _ => Pick() + " + 1",
        };

        private string Next()
        {
            string name = "v" + (++counter).ToString(CultureInfo.InvariantCulture);
            made.Add(name);
            return name;
        }

        private void Statement()
        {
            string c = (++counter).ToString(CultureInfo.InvariantCulture);
            switch (random.Next(17))
            {
                case 14:
                case 15:
                {
                    string m = "m" + c;
                    string n = "n" + c;
                    string p = "p" + c;
                    (string low, string high) = ProductRanges[random.Next(ProductRanges.Length)];
                    (string low2, string high2) = random.Next(3) == 0 ? (low, high) : ProductRanges[random.Next(ProductRanges.Length)];
                    string second = random.Next(4) == 0 ? m : n;
                    text.Append($"    let {m} = {Pick()}\n    let {n} = {Pick()}\n    var {p} = 0\n");
                    text.Append($"    if {m} >= {low} and {m} <= {high} and {second} >= {low2} and {second} <= {high2} {{\n        {p} = {m} * {second}\n    }}\n");
                    values.Add(p);
                    break;
                }

                case 16:
                {
                    text.Append($"    let {Next()} = b * {(random.Next(2) == 0 ? "b" : Pick())}\n");
                    break;
                }

                case 12:
                case 13:
                {
                    string helper = random.Next(2) == 0 ? "spread" : "some_up";
                    var items = new List<string>();
                    for (int i = random.Next(0, 4); i > 0; i--)
                    {
                        items.Add(random.Next(3) == 0 ? Pick() : Small());
                    }

                    text.Append($"    let {Next()} = {helper}([{string.Join(", ", items)}])\n");
                    break;
                }

                case 7:
                {
                    string k = "k" + c;
                    string r = "r" + c;
                    string sign = random.Next(2) == 0 ? "+" : "-";
                    string guard = random.Next(4) == 0 ? "true" : $"{k} > -1000 and {k} < 1000";
                    text.Append($"    var {k}: Int = {Pick()}\n    var {r} = 0\n    if {guard} {{\n        inc(mut {k})\n        inc(mut {k})\n        {r} = {k} {sign} {Big}\n    }}\n");
                    values.Add(r);
                    break;
                }

                case 8:
                {
                    string d = "d" + c;
                    string q = "q" + c;
                    string guard = ((string[])[$"{d} > 0", $"{d} != 0", $"{d} >= 0", $"{d} < -1"])[random.Next(4)];
                    string op = random.Next(2) == 0 ? "/" : "%";
                    text.Append($"    let {d} = {Pick()}\n    var {q} = 0\n    if {guard} {{\n        {q} = {Pick()} {op} {d}\n    }}\n");
                    values.Add(q);
                    break;
                }

                case 9:
                {
                    string op = random.Next(2) == 0 ? "/" : "%";
                    text.Append($"    let {Next()} = {Pick()} {op} {Pick()}\n");
                    break;
                }

                case 11:
                {
                    string r = Next();
                    text.Append($"    let {r} = guarded({Pick()}, {random.Next(-1, 2)})\n");
                    break;
                }

                case 10:
                {
                    string sign = random.Next(2) == 0 ? "+" : "-";
                    text.Append($"    let {Next()} = {Pick()} {sign} {Big}\n");
                    break;
                }

                case 0:
                {
                    string r = Next();
                    text.Append($"    let acct{c} = Acct(bal: {Small()})\n    let {r} = take(owned acct{c}, {Pick()})\n");
                    text.Append($"    let {Next()} = {r} + 1\n");
                    break;
                }

                case 1:
                {
                    string k = "k" + c;
                    text.Append($"    var {k} = 0\n    while {k} < {random.Next(0, 4)} and tick(mut {k}) {{\n        print(\"{{{k}}}\")\n    }}\n");
                    values.Add(k);
                    text.Append($"    let {Next()} = {Sum()}\n");
                    break;
                }

                case 2:
                {
                    string k = "k" + c;
                    text.Append($"    var {k} = 0\n    if tick(mut {k}) and {k} > 0 {{\n        bump(mut {k}, {Pick()})\n    }}\n");
                    values.Add(k);
                    text.Append($"    let {Next()} = {k} - 1\n");
                    break;
                }

                case 3:
                {
                    string g = random.Next(2) == 0 ? "ident" : "half";
                    string r = Next();
                    text.Append($"    let {r} = twice({g}, {Pick()})\n    let {Next()} = {r} + 1\n");
                    break;
                }

                case 4:
                {
                    string r = Next();
                    string item = random.Next(3) == 0 ? "1.5" : $"zero{c} / zero{c}";
                    text.Append($"    let zero{c} = 0.0\n    let fs{c} = [{item}]\n    var {r} = 0\n");
                    text.Append($"    if fs{c} == fs{c} {{\n        {r} = 1\n    }} else {{\n        {r} = {Pick()}\n    }}\n");
                    text.Append($"    let {Next()} = {r} + 1\n");
                    break;
                }

                case 5:
                {
                    string k = "k" + c;
                    text.Append($"    var {k}: Int = {Pick()}\n    for i{c} in 0..2 {{\n        bump(mut {k}, {Small()})\n    }}\n");
                    values.Add(k);
                    text.Append($"    let {Next()} = {k} + 1\n");
                    break;
                }

                default:
                    text.Append($"    let {Next()} = {Sum()}\n");
                    break;
            }
        }
    }
}
