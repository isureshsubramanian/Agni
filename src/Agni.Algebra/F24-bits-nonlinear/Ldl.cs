namespace Agni.Algebra;

public enum Definiteness
{
    PositiveDefinite,
    PositiveSemidefinite,
    Indefinite,
}

public sealed record LdlResult(
    Definiteness Kind,
    IReadOnlyList<IReadOnlyList<Rational>> Lower,
    IReadOnlyList<Rational> Diagonal,
    IReadOnlyList<Rational>? NegativeDirection);

public sealed record WeightedSquare(Rational Weight, Poly Base);

public sealed record QuadraticSquares(IReadOnlyList<Monomial> Basis, IReadOnlyList<WeightedSquare> Squares)
{
    public Poly Expand()
    {
        Poly total = Poly.Zero;
        foreach (WeightedSquare square in Squares)
        {
            total += (square.Base * square.Base).Scale(square.Weight);
        }

        return total;
    }
}

public static class Ldl
{
    public static LdlResult Decompose(IReadOnlyList<IReadOnlyList<Rational>> matrix)
    {
        ArgumentNullException.ThrowIfNull(matrix);
        int n = matrix.Count;
        var work = new Rational[n][];
        for (int i = 0; i < n; i++)
        {
            IReadOnlyList<Rational> row = matrix[i] ?? throw new ArgumentException($"Row {i} is missing.", nameof(matrix));
            if (row.Count != n)
            {
                throw new ArgumentException($"The matrix must be square: row {i} has {row.Count} entries, not {n}.", nameof(matrix));
            }

            work[i] = new Rational[n];
            for (int j = 0; j < n; j++)
            {
                work[i][j] = row[j] ?? throw new ArgumentException($"Entry ({i}, {j}) is missing.", nameof(matrix));
            }
        }

        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < i; j++)
            {
                if (work[i][j] != work[j][i])
                {
                    throw new ArgumentException($"The matrix must be symmetric: entry ({i}, {j}) is {work[i][j]} but ({j}, {i}) is {work[j][i]}.", nameof(matrix));
                }
            }
        }

        Rational[][] lower = Identity(n);
        var diagonal = new Rational[n];
        bool singular = false;
        for (int k = 0; k < n; k++)
        {
            Rational pivot = work[k][k];
            if (pivot.Sign < 0)
            {
                return Indefinite(lower, diagonal, k, Unit(n, k));
            }

            if (pivot.IsZero)
            {
                for (int j = k + 1; j < n; j++)
                {
                    if (!work[j][k].IsZero)
                    {
                        Rational[] direction = Unit(n, j);
                        direction[k] = -(work[j][j] + Rational.One) / (work[j][k] + work[j][k]);
                        return Indefinite(lower, diagonal, k, direction);
                    }
                }

                diagonal[k] = Rational.Zero;
                singular = true;
                continue;
            }

            diagonal[k] = pivot;
            for (int i = k + 1; i < n; i++)
            {
                lower[i][k] = work[i][k] / pivot;
            }

            for (int i = k + 1; i < n; i++)
            {
                if (lower[i][k].IsZero)
                {
                    continue;
                }

                for (int j = k + 1; j <= i; j++)
                {
                    Rational updated = work[i][j] - (lower[i][k] * work[k][j]);
                    work[i][j] = updated;
                    work[j][i] = updated;
                }
            }
        }

        return new LdlResult(singular ? Definiteness.PositiveSemidefinite : Definiteness.PositiveDefinite, Freeze(lower), diagonal, null);
    }

    public static (IReadOnlyList<Monomial> Basis, IReadOnlyList<IReadOnlyList<Rational>> Matrix) QuadraticMatrix(Poly quadratic)
    {
        ArgumentNullException.ThrowIfNull(quadratic);
        if (quadratic.TotalDegree > 2)
        {
            throw new ArgumentException($"{quadratic} has degree {quadratic.TotalDegree}; only degree 2 or less has a quadratic matrix.", nameof(quadratic));
        }

        var basis = new List<Monomial>();
        for (int i = 0; i < quadratic.VariableCount; i++)
        {
            basis.Add(Monomial.Variable(i));
        }

        basis.Add(Monomial.One);
        int n = basis.Count;
        var matrix = new Rational[n][];
        for (int i = 0; i < n; i++)
        {
            matrix[i] = new Rational[n];
            for (int j = 0; j < n; j++)
            {
                Rational coefficient = quadratic.CoefficientOf(basis[i] * basis[j]);
                matrix[i][j] = i == j ? coefficient : coefficient / Rational.FromInteger(2);
            }
        }

        return (basis, Freeze(matrix));
    }

    public static QuadraticSquares? SumOfSquares(Poly quadratic)
    {
        (IReadOnlyList<Monomial> basis, IReadOnlyList<IReadOnlyList<Rational>> matrix) = QuadraticMatrix(quadratic);
        LdlResult result = Decompose(matrix);
        if (result.Kind == Definiteness.Indefinite)
        {
            return null;
        }

        var squares = new List<WeightedSquare>();
        for (int k = 0; k < basis.Count; k++)
        {
            if (result.Diagonal[k].IsZero)
            {
                continue;
            }

            var terms = new List<Term>();
            for (int i = k; i < basis.Count; i++)
            {
                terms.Add(new Term(basis[i], result.Lower[i][k]));
            }

            squares.Add(new WeightedSquare(result.Diagonal[k], Poly.FromTerms(terms)));
        }

        return new QuadraticSquares(basis, squares);
    }

    private static LdlResult Indefinite(Rational[][] lower, Rational[] diagonal, int step, Rational[] transformed)
    {
        int n = transformed.Length;
        var direction = new Rational[n];
        for (int i = n - 1; i >= 0; i--)
        {
            Rational value = transformed[i];
            for (int j = i + 1; j < n; j++)
            {
                value -= lower[j][i] * direction[j];
            }

            direction[i] = value;
        }

        for (int k = step; k < n; k++)
        {
            diagonal[k] ??= Rational.Zero;
        }

        return new LdlResult(Definiteness.Indefinite, Freeze(lower), diagonal, direction);
    }

    private static Rational[][] Identity(int n)
    {
        var result = new Rational[n][];
        for (int i = 0; i < n; i++)
        {
            result[i] = Unit(n, i);
        }

        return result;
    }

    private static Rational[] Unit(int n, int index)
    {
        var result = new Rational[n];
        Array.Fill(result, Rational.Zero);
        result[index] = Rational.One;
        return result;
    }

    private static IReadOnlyList<IReadOnlyList<Rational>> Freeze(Rational[][] rows) => [.. rows.Select(static r => (IReadOnlyList<Rational>)r)];
}
