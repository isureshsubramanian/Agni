using System.Numerics;

namespace Agni.Prover;

public static class QuickScreen
{
    private const int MostPoints = 128;

    private const int MostWork = 25_000;

    private static readonly long[] Small = [1, 0, -1, 2, -2];

    public static string? Find(
        Formula goal, IReadOnlyList<Formula> facts, IReadOnlyList<string> names,
        Func<long[], int, (string? Reason, long Work)> confirm, SolverAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(names);
        ArgumentNullException.ThrowIfNull(confirm);
        ArgumentNullException.ThrowIfNull(account);
        if (names.Count == 0 || names.Count > account.Budget.MaxUnknowns || account.Spent)
        {
            return null;
        }

        var values = new long[names.Count];
        var screen = new Evaluation(account, names, values);
        int gridSize = 1;
        foreach (string _ in names)
        {
            gridSize = Math.Min(MostPoints, gridSize * Small.Length);
        }

        try
        {
            int nearby = names.Count * (Small.Length - 1);
            for (int point = 0; point < Math.Min(MostPoints, gridSize + nearby); point++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                screen.Spend(1);
                if (point > 0 && point <= nearby)
                {
                    int offset = point - 1;
                    Array.Fill(values, Small[0]);
                    values[offset / (Small.Length - 1)] = Small[1 + (offset % (Small.Length - 1))];
                }
                else
                {
                    int digits = point == 0 ? 0 : point - nearby;
                    for (int i = names.Count - 1; i >= 0; i--)
                    {
                        values[i] = Small[digits % Small.Length];
                        digits /= Small.Length;
                    }
                }

                if (screen.Truth(goal) == false && facts.All(f => screen.Truth(f) == true))
                {
                    (string? reason, long work) = confirm(values, screen.Remaining);
                    screen.Spend(work);
                    if (reason is not null)
                    {
                        return reason;
                    }
                }
            }
        }
        catch (OutOfBudget)
        {
        }

        return null;
    }

    private sealed class Evaluation(SolverAccount account, IReadOnlyList<string> names, long[] values)
    {
        private readonly Dictionary<string, int> indices = names.Select((name, index) => (name, index))
            .ToDictionary(static item => item.name, static item => item.index, StringComparer.Ordinal);

        private int used;

        public int Remaining => (int)Math.Clamp(account.Budget.FileWork - account.Used, 0, MostWork - used);

        public void Spend(long work)
        {
            if (work > Remaining)
            {
                account.Charge(Remaining);
                throw new OutOfBudget(SolverReason.OutOfSteps);
            }

            used += (int)work;
            account.Charge(work);
        }

        public bool? Truth(Formula formula)
        {
            Spend(1);
            return formula.Kind switch
            {
                FormulaKind.True => true,
                FormulaKind.False => false,
                FormulaKind.Not => !Truth(formula.A),
                FormulaKind.And => Both(formula.A, formula.B, false),
                FormulaKind.Or => Both(formula.A, formula.B, true),
                FormulaKind.Implies => Both(formula.A, formula.B, true, negateFirst: true),
                FormulaKind.Equal or FormulaKind.AtMost or FormulaKind.Below => Compare(formula),
                _ => null,
            };
        }

        private bool? Both(Formula first, Formula second, bool stop, bool negateFirst = false)
        {
            bool? left = Truth(first);
            if (negateFirst)
            {
                left = !left;
            }

            return left == stop ? stop : left is null ? null : Truth(second);
        }

        private bool? Compare(Formula formula) =>
            Number(formula.Left) is long left && Number(formula.Right) is long right
                ? formula.Kind switch
                {
                    FormulaKind.Equal => left == right,
                    FormulaKind.AtMost => left <= right,
                    _ => left < right,
                }
                : null;

        private long? Number(Term term)
        {
            Spend(1);
            switch (term.Kind)
            {
                case TermKind.Number:
                    return Fits(term.Value) ? (long)term.Value : null;
                case TermKind.Name:
                    return indices.TryGetValue(term.Head, out int at) ? values[at] : null;
                case TermKind.Apply:
                    return null;
            }

            if (Number(term.Args[0]) is not long left || Number(term.Args[1]) is not long right)
            {
                return null;
            }

            Int128? result = term.Kind switch
            {
                TermKind.Add => (Int128)left + right,
                TermKind.Subtract => (Int128)left - right,
                TermKind.Multiply => (Int128)left * right,
                TermKind.Divide => right == 0 ? null : (Int128)left / right,
                TermKind.Remainder => right == 0 ? null : (Int128)left % right,
                _ => null,
            };
            return result is Int128 value && value >= long.MinValue && value <= long.MaxValue ? (long)value : null;
        }

        private static bool Fits(BigInteger value) => value >= long.MinValue && value <= long.MaxValue;
    }
}
