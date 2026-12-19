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
        + "fn twice(g: fn(Int) -> Int, v: Int) -> Int {\n    return g(g(v))\n}\n\n";

    private static readonly long[] Edges =
    [
        long.MinValue, long.MinValue + 1, -(1L << 62), -1000, -1, 0, 1, 9, 1000, 1L << 62, long.MaxValue - 1, long.MaxValue,
    ];

    [Test]
    private static async Task Every_proved_safe_operation_never_stops_on_edge_inputs(CancellationToken cancellationToken)
    {
        var random = new Random(8);
        int provedSites = 0;
        int runs = 0;
        int programs = 60;
        for (int n = 0; n < programs; n++)
        {
            string source = Helpers + new Generator(random).Function();
            CoreProgram program = CoreKit.Lower(source, "diff.agni");
            VerificationReport report = Verifier.Verify(program, cancellationToken);
            var proved = new HashSet<string>(
                report.Overflows.Where(static o => o.Proved).Select(o => Verifier.Where(program, o.Operation.Span)),
                StringComparer.Ordinal);
            var promises = new HashSet<string>(
                report.Promises.Where(static p => p.Proved).Select(static p => p.Function + "|" + p.Promise.Text),
                StringComparer.Ordinal);
            provedSites += proved.Count;
            foreach (long a in Edges)
            {
                foreach (long b in Edges)
                {
                    runs++;
                    CoreRunResult run = await CoreInterpreter.CallAsync(
                        program,
                        "f",
                        [a, b],
                        TextWriter.Null,
                        new CoreRunLimits { StepBudget = 20_000 },
                        cancellationToken).ConfigureAwait(false);
                    if (run.Outcome == CoreRunOutcome.Finished || run.StopMessage is not { } message)
                    {
                        continue;
                    }

                    Match overflow = OverflowAt().Match(message);
                    string where = overflow.Success ? "line " + overflow.Groups[1].Value + ", column " + overflow.Groups[2].Value : string.Empty;
                    Check.True(!proved.Contains(where), $"f({a}, {b}) stops at a proved-safe operation: {message}\n{source}");
                    Match broke = BrokePromise().Match(message);
                    Check.True(
                        !broke.Success || !promises.Contains(broke.Groups[1].Value + "|" + broke.Groups[2].Value),
                        $"f({a}, {b}) breaks a proved promise: {message}\n{source}");
                }
            }
        }

        Check.True(provedSites >= 50, $"the programs have proved-safe operations to test ({provedSites} in {programs} programs, {runs} runs)");
    }

    [GeneratedRegex(@"whole-number overflow in .* at diff\.agni:(\d+):(\d+)")]
    private static partial Regex OverflowAt();

    [GeneratedRegex(@"stopped the program: (\S+) broke its promise (.*) at diff\.agni")]
    private static partial Regex BrokePromise();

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

        public string Function()
        {
            text.Append("fn f(a: Int, b: Int) -> Int {\n");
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
            switch (random.Next(7))
            {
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
                    text.Append($"    var {k} = {Pick()}\n    for i{c} in 0..2 {{\n        bump(mut {k}, {Small()})\n    }}\n");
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
