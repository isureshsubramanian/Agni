using Agni.Diagnostics;
using Agni.Lock;
using Agni.Tests.Tooling;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class Review6FoundTests
{
    private const string Subtract =
        "fn sub(a: Int, b: Int) -> Int\n    requires a >= b\n    ensures result >= 0\n{\n    return a - b\n}\n";

    [Test(FullGate = true)]
    private static Task Contract_lock_checks_parameter_names(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("swapped names", Swapping_parameter_names_under_an_unchanged_promise_is_refused),
                ("unchanged names", An_unchanged_header_and_promise_still_pass_the_lock),
            ], cancellationToken);

    private static async Task Swapping_parameter_names_under_an_unchanged_promise_is_refused(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string swapped = Subtract
            .Replace("fn sub(a: Int, b: Int)", "fn sub(b: Int, a: Int)", StringComparison.Ordinal)
            .Replace("return a - b", "return b - a", StringComparison.Ordinal);
        IReadOnlyList<Diagnostic> found = Locked(Subtract, swapped);
        Check.True(
            found.Count > 0,
            "sub(5, 3) was allowed by the approved 'requires a >= b' and is refused by the new header, so callers are asked more without approval");
        Check.True(
            found.Any(static d => d.Code == DiagnosticCodes.PromiseChangedSinceApproval.Code),
            "the changed header is reported as a changed promise: " + string.Join("; ", found.Select(static d => d.Code + " " + d.Message)));
    }

    private static async Task An_unchanged_header_and_promise_still_pass_the_lock(CancellationToken cancellationToken)
    {
        await Task.Yield();
        IReadOnlyList<Diagnostic> found = Locked(Subtract, Subtract.Replace("return a - b", "return a - b + 0", StringComparison.Ordinal));
        Check.Equal(0, found.Count, "only the body changed: " + string.Join("; ", found.Select(static d => d.Message)));
    }

    internal static async Task Not_before_and_reads_differently_from_not_of_the_whole_and(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string onlyFirst = Reading("not (n > low) and n < high");
        string whole = Reading("not (n > low and n < high)");
        Check.True(
            !string.Equals(onlyFirst, whole, StringComparison.Ordinal),
            "two different promises read the same: '" + onlyFirst + "'");
    }

    internal static async Task Brackets_around_or_inside_and_are_kept_in_the_reading(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string grouped = Reading("(n > low or n > high) and n > 0");
        string plain = Reading("n > low or n > high and n > 0");
        Check.True(
            !string.Equals(grouped, plain, StringComparison.Ordinal),
            "two different promises read the same: '" + grouped + "'");
    }

    internal static async Task An_implication_joined_with_and_does_not_read_as_if_then_both(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string grouped = Reading("(not (n > low) or n > high) and n > 0");
        string plain = Reading("not (n > low) or n > high and n > 0");
        Check.True(
            !string.Equals(grouped, plain, StringComparison.Ordinal),
            "two different promises read the same: '" + grouped + "'");
    }

    internal static async Task Old_of_a_sum_reads_differently_from_a_sum_with_old_on_one_side(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string whole = Reading("result == old(n + low)");
        string oneSide = Reading("result == n + old(low)");
        Check.True(
            !string.Equals(whole, oneSide, StringComparison.Ordinal),
            "two different promises read the same: '" + whole + "'");
    }

    [Test(FullGate = true)]
    private static async Task Contracts_approve_writes_the_baseline_and_shows_what_changed(CancellationToken cancellationToken)
    {
        using CliKit kit = CliKit.Open("f17-review6-approve");
        await kit.WriteAsync("half.agni", Halving + "\nfn main() {\n    print(\"{half(4)}\")\n}\n", cancellationToken).ConfigureAwait(false);
        ProcessResult approved = await kit.AgniAsync(cancellationToken, "contracts", "half.agni", "--approve").ConfigureAwait(false);
        Check.Equal(0, approved.ExitCode, "D-239: 'agni contracts --approve' writes the baseline; got: " + approved.Error);
        Check.True(File.Exists(Path.Combine(kit.Folder, "half.baseline.json")), "the baseline file is written");
        Check.Contains("requires n >= 0", approved.Output);
    }

    [Test(FullGate = true)]
    private static async Task A_baseline_counting_an_accepted_lower_verdict_can_be_read(CancellationToken cancellationToken)
    {
        await Task.Yield();
        string json = BaselineJson(Sheet(Halving));
        int verdict = json.IndexOf("\"verdict\": ", StringComparison.Ordinal);
        Check.True(verdict > 0, "the baseline lists a verdict");
        string counted = json.Insert(verdict, "\"acceptedLower\": true, ")
            .Replace("\"assumptionCount\": 0", "\"assumptionCount\": 1", StringComparison.Ordinal);
        Check.True(!counted.Contains("\"assumptionCount\": 0", StringComparison.Ordinal), "the count was raised in the test input");
        (Baseline? unexplained, _) = Baseline.Read(json.Replace("\"assumptionCount\": 0", "\"assumptionCount\": 1", StringComparison.Ordinal));
        Check.True(unexplained is null, "a count that nothing listed explains is still refused");
        (Baseline? baseline, IReadOnlyList<string> problems) = Baseline.Read(counted);
        Check.True(
            baseline is not null,
            "D-239 counts accepted lower verdicts as assumptions, so a count above the .NET bindings is valid; problems: " + string.Join("; ", problems));
    }

    private abstract record Promise
    {
        public abstract string Canonical { get; }
    }

    private sealed record Atom(string Text) : Promise
    {
        public override string Canonical => Text;
    }

    private sealed record Not(Promise Operand) : Promise
    {
        public override string Canonical => "not(" + Operand.Canonical + ")";
    }

    private sealed record Join(string Word, Promise Left, Promise Right) : Promise
    {
        public override string Canonical => Word + "[" + string.Join(", ", Flat().Select(static p => p.Canonical)) + "]";

        private IEnumerable<Promise> Flat()
        {
            foreach (Promise side in (Promise[])[Left, Right])
            {
                if (side is Join inner && inner.Word == Word)
                {
                    foreach (Promise part in inner.Flat())
                    {
                        yield return part;
                    }
                }
                else
                {
                    yield return side;
                }
            }
        }
    }

    private static readonly string[] Atoms =
    [
        "n > low", "n < high", "n > 0", "result == low", "result == (n > low)",
        "result == old(n + low)", "result == n + old(low)", "result == old(n) + low",
        "result == n * (low + high)", "result == n * low + high", "low <= n and n <= high",
    ];

    private static Promise Make(Random random, int depth)
    {
        int pick = depth >= 3 ? 0 : random.Next(4);
        return pick switch
        {
            1 => new Not(Make(random, depth + 1)),
            2 => new Join("and", Make(random, depth + 1), Make(random, depth + 1)),
            3 => new Join("or", Make(random, depth + 1), Make(random, depth + 1)),
            _ => new Atom(Atoms[random.Next(Atoms.Length)]),
        };
    }

    private static string Write(Promise promise, Random random)
    {
        string text = promise switch
        {
            Atom atom => atom.Text.Contains(" and ", StringComparison.Ordinal) ? "(" + atom.Text + ")" : atom.Text,
            Not negated => "not (" + Write(negated.Operand, random) + ")",
            Join join => Side(join.Left, join, random, left: true) + " " + join.Word + " " + Side(join.Right, join, random, left: false),
            _ => throw new InvalidOperationException("unknown promise"),
        };
        return text;
    }

    private static string Side(Promise side, Join parent, Random random, bool left)
    {
        string text = Write(side, random);
        bool needed = side is Join inner && (inner.Word == "or" && parent.Word == "and" || !left);
        return needed || random.Next(3) == 0 ? "(" + text + ")" : text;
    }

    internal static async Task Different_random_promises_never_read_the_same(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var random = new Random(238);
        var seen = new Dictionary<string, (string Canonical, string Source)>(StringComparer.Ordinal);
        for (int i = 0; i < 400; i++)
        {
            Promise promise = Make(random, 0);
            string source = Write(promise, random);
            string reading = Reading(source);
            if (seen.TryGetValue(reading, out (string Canonical, string Source) earlier))
            {
                Check.True(
                    string.Equals(earlier.Canonical, promise.Canonical, StringComparison.Ordinal),
                    "'" + earlier.Source + "' and '" + source + "' mean different things but both read '" + reading + "'");
            }
            else
            {
                seen[reading] = (promise.Canonical, source);
            }
        }

        Check.True(seen.Count > 100, "the test made many different promises");
    }
}
