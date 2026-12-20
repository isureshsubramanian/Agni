using System.Globalization;
using System.Numerics;
using System.Text;

namespace Agni.Tests.Kernel;

internal sealed record Problem(string Goal, IReadOnlyList<string> Assumptions, string Certificate);

internal sealed record ProblemPair(string Family, int Seed, Problem Valid, Problem Falsified);

internal static class RandomCertificates
{
    private static readonly string[] Rules =
    [
        "hyp", "goal", "assume", "close", "true", "contra", "notnot", "and-intro", "and-elim", "or-intro", "or-elim",
        "imp-elim", "imp-or", "not-and", "not-or", "not-imp", "not-forall", "not-exists", "inst", "witness", "alpha",
        "refl", "subst", "neq", "lin", "divbound",
    ];

    public static ProblemPair Make(int seed)
    {
        var random = new Random(seed);
        return (seed % 5) switch
        {
            0 => Linear(random, seed),
            1 => Rounding(random, seed),
            2 => Quantified(random, seed),
            3 => Quotient(random, seed),
            _ => Chain(random, seed),
        };
    }

    public static IEnumerable<string> Mutants(string certificate, int seed, int count)
    {
        var random = new Random(seed);
        for (int i = 0; i < count; i++)
        {
            yield return Mutate(certificate, random);
        }
    }

    private static ProblemPair Linear(Random random, int seed)
    {
        int atoms = random.Next(1, 4);
        long[] model = [.. Enumerable.Range(0, atoms).Select(_ => (long)random.Next(-20, 21))];
        int rows = random.Next(1, 4);
        var coefficients = new List<long[]>();
        var bounds = new List<long>();
        var factors = new List<long>();
        long[] total = new long[atoms];
        long totalBound = 0;
        for (int i = 0; i < rows; i++)
        {
            long[] row = [.. Enumerable.Range(0, atoms).Select(_ => (long)random.Next(-5, 6))];
            long bound = Value(row, model) + random.Next(0, 4);
            long factor = random.Next(1, 5);
            coefficients.Add(row);
            bounds.Add(bound);
            factors.Add(factor);
            totalBound += factor * bound;
            for (int j = 0; j < atoms; j++)
            {
                total[j] += factor * row[j];
            }
        }

        string[] assumptions = [.. coefficients.Select((row, i) => $"(<= {Expression(row, random)} {N(bounds[i])})")];
        string sum = Expression(total, random);
        Problem Make(long limit)
        {
            string goal = $"(<= {sum} {N(limit)})";
            var steps = new List<string>();
            for (int i = 0; i < rows; i++)
            {
                steps.Add($"{i + 1} hyp {i + 1} : {assumptions[i]}");
            }

            steps.Add($"{rows + 1} goal : (not {goal})");
            string cited = string.Join(' ', factors.Select((f, i) => $"#{i + 1} {N(f)}"));
            steps.Add($"{rows + 2} lin {cited} #{rows + 1} 1 : false");
            return new Problem(goal, assumptions, KernelTrapTests.Certificate([.. steps]));
        }

        return new ProblemPair(
            "linear",
            seed,
            Make(totalBound + random.Next(0, 3)),
            Make(Value(total, model) - 1 - random.Next(0, 3)));
    }

    private static ProblemPair Rounding(Random random, int seed)
    {
        long divisor = random.Next(2, 7);
        long value = random.Next(-30, 31);
        long remainder = random.Next(0, (int)divisor);
        bool upper = random.Next(2) == 0;
        string assumption = upper
            ? $"(<= (* {N(divisor)} x) {N((divisor * value) + remainder)})"
            : $"(<= {N((divisor * value) - remainder)} (* {N(divisor)} x))";
        Problem Make(long limit)
        {
            string goal = upper ? $"(<= x {N(limit)})" : $"(<= {N(limit)} x)";
            return new Problem(
                goal,
                [assumption],
                KernelTrapTests.Certificate(
                    $"1 hyp 1 : {assumption}",
                    $"2 lin #1 1 : {goal}",
                    $"3 goal : (not {goal})",
                    "4 contra #2 #3 : false"));
        }

        long wrong = upper ? value - 1 - random.Next(0, 3) : value + 1 + random.Next(0, 3);
        return new ProblemPair("rounding", seed, Make(value), Make(wrong));
    }

    private static ProblemPair Quantified(Random random, int seed)
    {
        long offset = random.Next(-10, 11);
        string function = "f" + random.Next(0, 5).ToString(CultureInfo.InvariantCulture);
        string[] assumptions = [$"(forall y (<= ({function} y) (+ y {N(offset)})))", "(= a b)"];
        Problem Make(long limit)
        {
            string goal = $"(<= ({function} b) (+ a {N(limit)}))";
            return new Problem(
                goal,
                assumptions,
                KernelTrapTests.Certificate(
                    $"1 hyp 1 : {assumptions[0]}",
                    $"2 hyp 2 : {assumptions[1]}",
                    $"3 inst #1 b : (<= ({function} b) (+ b {N(offset)}))",
                    $"4 goal : (not {goal})",
                    "5 refl : (= a a)",
                    "6 subst #2 #5 : (= b a)",
                    $"7 subst #6 #3 : (<= ({function} b) (+ a {N(offset)}))",
                    "8 lin #7 1 #4 1 : false"));
        }

        return new ProblemPair("quantified", seed, Make(offset + random.Next(0, 4)), Make(offset - 1 - random.Next(0, 3)));
    }

    private static ProblemPair Quotient(Random random, int seed)
    {
        string[] divisors = ["d", "(+ d k)", "(g d)"];
        string[] dividends = ["a", "(+ x 1)", "(- a b)"];
        string divisor = divisors[random.Next(divisors.Length)];
        string dividend = dividends[random.Next(dividends.Length)];
        string quotient = $"(/ {dividend} {divisor})";
        bool nonNegative = random.Next(2) == 0;
        long least = random.Next(1, 5);
        long margin = random.Next(0, 6);
        long slack = random.Next(0, 4);
        string[] assumptions =
        [
            $"(<= {N(least)} {divisor})",
            nonNegative ? $"(<= {N(margin)} {dividend})" : $"(<= {dividend} {N(-margin)})",
        ];
        string sign = nonNegative ? $"(<= 0 {dividend})" : $"(<= {dividend} 0)";
        string bounds = nonNegative
            ? $"(and (<= 0 {quotient}) (<= {quotient} {dividend}))"
            : $"(and (<= {dividend} {quotient}) (<= {quotient} 0))";
        string half = nonNegative ? $"(<= {quotient} {dividend})" : $"(<= {dividend} {quotient})";
        Problem Make(string goal) =>
            new(
                goal,
                assumptions,
                KernelTrapTests.Certificate(
                    $"1 hyp 1 : {assumptions[0]}",
                    $"2 hyp 2 : {assumptions[1]}",
                    $"3 lin #1 1 : (<= 1 {divisor})",
                    $"4 lin #2 1 : {sign}",
                    $"5 divbound #3 #4 : {bounds}",
                    $"6 and-elim #5 : {half}",
                    $"7 goal : (not {goal})",
                    "8 lin #6 1 #7 1 : false"));

        string valid = nonNegative ? $"(<= {quotient} (+ {dividend} {N(slack)}))" : $"(<= (- {dividend} {N(slack)}) {quotient})";
        string falsified = nonNegative ? $"(<= {quotient} {N(-1 - slack)})" : $"(<= {N(1 + slack)} {quotient})";
        return new ProblemPair("quotient", seed, Make(valid), Make(falsified));
    }

    private static ProblemPair Chain(Random random, int seed)
    {
        int length = random.Next(1, 7);
        string[] names = [.. Enumerable.Range(0, length + 1).Select(i => "p" + i.ToString(CultureInfo.InvariantCulture))];
        var assumptions = new List<string> { names[0] };
        for (int i = 0; i < length; i++)
        {
            assumptions.Add($"(implies {names[i]} {names[i + 1]})");
        }

        Problem Make(string goal)
        {
            var steps = new List<string>();
            for (int i = 0; i < assumptions.Count; i++)
            {
                steps.Add($"{i + 1} hyp {i + 1} : {assumptions[i]}");
            }

            int last = 1;
            for (int i = 0; i < length; i++)
            {
                int next = steps.Count + 1;
                steps.Add($"{next} imp-elim #{i + 2} #{last} : {names[i + 1]}");
                last = next;
            }

            int goalStep = steps.Count + 1;
            steps.Add($"{goalStep} goal : (not {goal})");
            steps.Add($"{goalStep + 1} contra #{last} #{goalStep} : false");
            return new Problem(goal, assumptions, KernelTrapTests.Certificate([.. steps]));
        }

        return new ProblemPair("chain", seed, Make(names[length]), Make("q"));
    }

    private static string Mutate(string certificate, Random random)
    {
        string[] lines = certificate.Split('\n');
        int body = lines.Length - 1;
        int line = random.Next(0, body);
        switch (random.Next(0, 8))
        {
            case 0:
                return string.Join('\n', lines.Where((_, i) => i != line));
            case 1:
                return string.Join('\n', lines.Take(line + 1).Append(lines[line]).Concat(lines.Skip(line + 1)));
            case 2:
                int other = random.Next(0, body);
                (lines[line], lines[other]) = (lines[other], lines[line]);
                return string.Join('\n', lines);
            case 3:
                lines[line] = ReplaceWord(lines[line], random, static w => w.TrimStart('#', '-').All(char.IsAsciiDigit) && w.Any(char.IsAsciiDigit), (w, r) => Nudge(w, r));
                return string.Join('\n', lines);
            case 4:
                lines[line] = ReplaceWord(lines[line], random, static w => Rules.Contains(w), (_, r) => Rules[r.Next(Rules.Length)]);
                return string.Join('\n', lines);
            case 5:
                string[] names = [.. Words(certificate).Where(static w => char.IsAsciiLetter(w[0]) && !Rules.Contains(w)).Distinct()];
                lines[line] = ReplaceWord(lines[line], random, static w => char.IsAsciiLetter(w[0]) && !Rules.Contains(w), (_, r) => names[r.Next(names.Length)]);
                return string.Join('\n', lines);
            case 6:
                if (lines[line].Length > 0)
                {
                    var text = new StringBuilder(lines[line]);
                    text[random.Next(text.Length)] = (char)random.Next(32, 127);
                    lines[line] = text.ToString();
                }

                return string.Join('\n', lines);
            default:
                return certificate[..random.Next(0, certificate.Length)];
        }
    }

    private static string Nudge(string word, Random random)
    {
        bool reference = word.StartsWith('#');
        BigInteger number = BigInteger.Parse(word.TrimStart('#'), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        BigInteger changed = random.Next(0, 4) switch
        {
            0 => number + 1,
            1 => number - 1,
            2 => number * 2,
            _ => -number,
        };
        return reference
            ? "#" + BigInteger.Abs(changed).ToString(CultureInfo.InvariantCulture)
            : changed.ToString(CultureInfo.InvariantCulture);
    }

    private static string ReplaceWord(string line, Random random, Func<string, bool> pick, Func<string, Random, string> replace)
    {
        var spans = new List<(int Start, int Length)>();
        int start = -1;
        for (int i = 0; i <= line.Length; i++)
        {
            bool part = i < line.Length && line[i] is not (' ' or '(' or ')' or ':');
            if (part && start < 0)
            {
                start = i;
            }
            else if (!part && start >= 0)
            {
                if (pick(line[start..i]))
                {
                    spans.Add((start, i - start));
                }

                start = -1;
            }
        }

        if (spans.Count == 0)
        {
            return line;
        }

        (int at, int length) = spans[random.Next(spans.Count)];
        return line[..at] + replace(line.Substring(at, length), random) + line[(at + length)..];
    }

    private static string[] Words(string text) =>
        text.Split([' ', '(', ')', ':', '\n'], StringSplitOptions.RemoveEmptyEntries);

    private static long Value(long[] row, long[] model)
    {
        long sum = 0;
        for (int j = 0; j < row.Length; j++)
        {
            sum += row[j] * model[j];
        }

        return sum;
    }

    private static string Expression(long[] row, Random random)
    {
        var parts = new List<string>();
        for (int j = 0; j < row.Length; j++)
        {
            string atom = "x" + j.ToString(CultureInfo.InvariantCulture);
            if (row[j] == 0)
            {
                continue;
            }

            parts.Add(random.Next(3) switch
            {
                0 when row[j] == 1 => atom,
                1 when row[j] < 0 => $"(- 0 (* {N(-row[j])} {atom}))",
                2 => $"(* {atom} {N(row[j])})",
                _ => $"(* {N(row[j])} {atom})",
            });
        }

        if (parts.Count == 0)
        {
            return "0";
        }

        while (parts.Count > 1)
        {
            int i = random.Next(parts.Count - 1);
            parts[i] = $"(+ {parts[i]} {parts[i + 1]})";
            parts.RemoveAt(i + 1);
        }

        return parts[0];
    }

    private static string N(long value) => value.ToString(CultureInfo.InvariantCulture);
}
