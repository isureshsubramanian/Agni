namespace Agni.Prover;

internal sealed class RefutationKey : IEquatable<RefutationKey>
{
    private readonly Formula[] facts;

    private readonly int products;

    private readonly int hash;

    public RefutationKey(Formula[] facts, int products)
    {
        this.facts = facts;
        this.products = products;
        var mixed = new HashCode();
        mixed.Add(products);
        foreach (Formula fact in facts)
        {
            mixed.Add(fact);
        }

        hash = mixed.ToHashCode();
    }

    public bool Equals(RefutationKey? other) =>
        other is not null && hash == other.hash && products == other.products && facts.AsSpan().SequenceEqual(other.facts);

    public override bool Equals(object? obj) => Equals(obj as RefutationKey);

    public override int GetHashCode() => hash;
}
