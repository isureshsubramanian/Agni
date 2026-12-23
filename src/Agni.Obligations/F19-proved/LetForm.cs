using System.Numerics;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed class LetForm
{
    private LetForm(SortedDictionary<string, BigInteger> coefficients, BigInteger constant)
    {
        Coefficients = coefficients;
        Constant = constant;
    }

    public SortedDictionary<string, BigInteger> Coefficients { get; }

    public BigInteger Constant { get; private set; }

    public static LetForm? Of(Term term, IReadOnlyDictionary<string, LetForm> known)
    {
        var form = new LetForm(new SortedDictionary<string, BigInteger>(StringComparer.Ordinal), BigInteger.Zero);
        return form.Add(term, BigInteger.One, known) ? form : null;
    }

    private bool Add(Term term, BigInteger factor, IReadOnlyDictionary<string, LetForm> known)
    {
        switch (term.Kind)
        {
            case TermKind.Number:
                Constant += factor * term.Value;
                return true;
            case TermKind.Name when known.TryGetValue(term.Text, out LetForm? earlier):
                foreach ((string name, BigInteger coefficient) in earlier.Coefficients)
                {
                    AddAtom(name, factor * coefficient);
                }

                Constant += factor * earlier.Constant;
                return true;
            case TermKind.Name:
                AddAtom(term.Text, factor);
                return true;
            case TermKind.Add:
                return Add(term.Args[0], factor, known) && Add(term.Args[1], factor, known);
            case TermKind.Subtract:
                return Add(term.Args[0], factor, known) && Add(term.Args[1], -factor, known);
            case TermKind.Multiply when term.Args[0].IsNumber:
                return Add(term.Args[1], factor * term.Args[0].Value, known);
            case TermKind.Multiply when term.Args[1].IsNumber:
                return Add(term.Args[0], factor * term.Args[1].Value, known);
            default:
                return false;
        }
    }

    private void AddAtom(string name, BigInteger amount)
    {
        BigInteger total = Coefficients.GetValueOrDefault(name) + amount;
        if (total.IsZero)
        {
            Coefficients.Remove(name);
        }
        else
        {
            Coefficients[name] = total;
        }
    }

    public Term ToTerm()
    {
        Term? sum = null;
        foreach ((string name, BigInteger coefficient) in Coefficients)
        {
            Term part = Term.Multiply(Term.Number(coefficient), Term.Name(name));
            sum = sum is null ? part : Term.Add(sum, part);
        }

        return sum is null ? Term.Number(Constant) : Term.Add(sum, Term.Number(Constant));
    }
}
