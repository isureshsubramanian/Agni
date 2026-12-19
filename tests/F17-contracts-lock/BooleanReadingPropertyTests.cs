using Agni.Tests.Functions;
using Agni.TestRunner;
using static Agni.Tests.Contracts.ContractsKit;

namespace Agni.Tests.Contracts;

internal static class BooleanReadingPropertyTests
{
    private const int Or = 0;
    private const int And = 1;
    private const int Not = 2;
    private const int Compare = 3;
    private const int Atom = 4;

    private static readonly string[] Variables = ["a", "b", "c", "d", "n > low"];

    private abstract record Node
    {
        public abstract int Level { get; }

        public abstract bool Value(int row);
    }

    private sealed record Variable(int Index) : Node
    {
        public override int Level => Index == 4 ? Compare : Atom;

        public override bool Value(int row) => ((row >> Index) & 1) == 1;
    }

    private sealed record Negation(Node Operand) : Node
    {
        public override int Level => Not;

        public override bool Value(int row) => !Operand.Value(row);
    }

    private sealed record Binary(string Word, Node Left, Node Right) : Node
    {
        public override int Level => Word switch
        {
            "or" => Or,
            "and" => And,
            _ => Compare,
        };

        public override bool Value(int row) => Word switch
        {
            "or" => Left.Value(row) || Right.Value(row),
            "and" => Left.Value(row) && Right.Value(row),
            "==" => Left.Value(row) == Right.Value(row),
            _ => Left.Value(row) != Right.Value(row),
        };
    }

    private static readonly string[] Words = ["and", "or", "==", "!="];

    private static Node Make(Random random, int depth)
    {
        int pick = depth >= 3 ? 0 : random.Next(depth == 0 ? 1 : 0, 4);
        return pick switch
        {
            1 => new Negation(Make(random, depth + 1)),
            2 or 3 => new Binary(Words[random.Next(Words.Length)], Make(random, depth + 1), Make(random, depth + 1)),
            _ => new Variable(random.Next(Variables.Length)),
        };
    }

    private static string Write(Node node, Random random)
    {
        string text = node switch
        {
            Variable variable => Variables[variable.Index],
            Negation negation => "not " + Operand(negation.Operand, Compare, random),
            Binary binary when binary.Level == Compare =>
                Operand(binary.Left, Atom, random) + " " + binary.Word + " " + Operand(binary.Right, Atom, random),
            Binary binary => Operand(binary.Left, binary.Level, random) + " " + binary.Word + " " + Operand(binary.Right, binary.Level + 1, random),
            _ => throw new InvalidOperationException("unknown node"),
        };
        return text;
    }

    private static string Operand(Node node, int lowest, Random random)
    {
        string text = Write(node, random);
        bool needed = node.Level < lowest && !(node is Negation && lowest == Compare);
        return needed || random.Next(4) == 0 ? "(" + text + ")" : text;
    }

    private static IEnumerable<Node> Regroupings(Node node)
    {
        switch (node)
        {
            case Negation negation:
                if (negation.Operand is Binary inside)
                {
                    yield return inside with { Left = new Negation(inside.Left) };
                }

                foreach (Node operand in Regroupings(negation.Operand))
                {
                    yield return new Negation(operand);
                }

                break;
            case Binary binary:
                if (binary.Left is Binary left)
                {
                    yield return left with { Right = binary with { Left = left.Right } };
                }

                if (binary.Right is Binary right)
                {
                    yield return right with { Left = binary with { Right = right.Left } };
                }

                if (binary.Left is Negation negated)
                {
                    yield return new Negation(binary with { Left = negated.Operand });
                }

                foreach (Node left2 in Regroupings(binary.Left))
                {
                    yield return binary with { Left = left2 };
                }

                foreach (Node right2 in Regroupings(binary.Right))
                {
                    yield return binary with { Right = right2 };
                }

                break;
        }
    }

    private static string Table(Node node) =>
        string.Concat(Enumerable.Range(0, 1 << Variables.Length).Select(row => node.Value(row) ? '1' : '0'));

    private static string Program(string promise) =>
        "fn f(a: Bool, b: Bool, c: Bool, d: Bool, n: Int, low: Int) -> Bool\n    ensures " + promise + "\n{\n    return true\n}\n";

    [Test(FullGate = true)]
    private static Task Generated_boolean_readings_distinguish_promises(CancellationToken cancellationToken) =>
        CaseRows.RunAsync(
            [
                ("equivalences", Different_boolean_promises_with_equivalences_never_read_the_same),
                ("random promises", Review6FoundTests.Different_random_promises_never_read_the_same),
            ], cancellationToken);

    private static async Task Different_boolean_promises_with_equivalences_never_read_the_same(CancellationToken cancellationToken)
    {
        await Task.Yield();
        var random = new Random(1212);
        var seen = new Dictionary<string, (string Table, string Source)>(StringComparer.Ordinal);
        int checkedPrograms = 0;
        for (int i = 0; i < 1500; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Node generated = Make(random, 0);
            foreach (Node promise in Regroupings(generated).Prepend(generated))
            {
                string source = Write(promise, random);
                string program = Program(source);
                if (seen.Count % 20 == 0)
                {
                    Check.True(!CoreKit.Checked(program).HasErrors, "the generated promise typechecks: " + source);
                    checkedPrograms++;
                }

                string reading = Sheet(program).Functions[0].Promises[0].Reading;
                string table = Table(promise);
                if (seen.TryGetValue(reading, out (string Table, string Source) earlier))
                {
                    Check.True(
                        string.Equals(earlier.Table, table, StringComparison.Ordinal),
                        "'" + earlier.Source + "' and '" + source + "' mean different things but both read '" + reading + "'");
                }
                else
                {
                    seen[reading] = (table, source);
                }
            }
        }

        Check.True(seen.Count > 500 && checkedPrograms > 100, "the test made many different promises");
    }

    internal static async Task An_equivalence_inside_and_reads_differently_from_an_and_inside_an_equivalence(CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        string inside = Sheet(Program("(a == (b == c)) or d")).Functions[0].Promises[0].Reading;
        string outside = Sheet(Program("a == (b == c or d)")).Functions[0].Promises[0].Reading;
        Check.True(!string.Equals(inside, outside, StringComparison.Ordinal), "two different promises read the same: '" + inside + "'");
    }
}
