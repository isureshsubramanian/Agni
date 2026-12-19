using System.Globalization;
using System.Numerics;
using Agni.Algebra;
using Agni.Kernel;

namespace Agni.Prover;

internal static class IntegerCuts
{
    public static IntegerSearchResult Search(
        IReadOnlyList<(LinearForm Form, bool Equality, int Step)> facts,
        IReadOnlyList<Term> atoms,
        SolverAccount account,
        CancellationToken cancellationToken)
    {
        long remaining = account.Budget.FileWork - account.Used;
        if (facts.Count * (facts.Count + (long)atoms.Count) > remaining)
        {
            return new IntegerSearchResult(LpStatus.OutOfSteps, null, 0);
        }

        var rows = new List<LinearConstraint>(facts.Count);
        foreach ((LinearForm form, bool equality, _) in facts)
        {
            Rational[] coefficients = [.. atoms.Select(atom => Rational.FromInteger(form.Coefficients.GetValueOrDefault(atom.Text)))];
            rows.Add(new LinearConstraint(coefficients, equality ? Relation.Equal : Relation.AtMost, Rational.FromInteger(-form.Constant)));
        }

        account.Starting?.Invoke();
        return BranchAndBound.Refute(
            atoms.Count, rows, account.AlgebraLimits.Simplex, remaining,
            ProofKernel.MaxDepth, cancellationToken);
    }

    public static int Emit(
        CertificateWriter writer, IntegerRefutation tree, IReadOnlyList<Term> atoms, List<int> steps)
    {
        if (tree is IntegerLeaf leaf)
        {
            BigInteger denominator = BigInteger.One;
            foreach (Rational factor in leaf.Multipliers)
            {
                denominator = (denominator / BigInteger.GreatestCommonDivisor(denominator, factor.Denominator)) * factor.Denominator;
            }

            var citations = new List<string>();
            for (int i = 0; i < steps.Count; i++)
            {
                Rational factor = leaf.Multipliers[i];
                if (!factor.IsZero)
                {
                    BigInteger scaled = factor.Numerator * (denominator / factor.Denominator);
                    citations.Add(CertificateWriter.Ref(steps[i]) + " " + scaled.ToString(CultureInfo.InvariantCulture));
                }
            }

            writer.Spend(steps.Count);
            return writer.Add("lin", string.Join(' ', citations), Formula.False);
        }

        var split = (IntegerSplit)tree;
        Formula lower = Formula.AtMost(atoms[split.Column], Term.Number(split.Floor));
        int assumed = writer.Add("assume", string.Empty, lower);
        steps.Add(assumed);
        int falseBelow = Emit(writer, split.Lower, atoms, steps);
        steps[^1] = writer.Add("close", CertificateWriter.Ref(assumed) + " " + CertificateWriter.Ref(falseBelow), Formula.Not(lower));
        int falseAbove = Emit(writer, split.Upper, atoms, steps);
        steps.RemoveAt(steps.Count - 1);
        return falseAbove;
    }
}
