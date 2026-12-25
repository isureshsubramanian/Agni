namespace Agni.Semantics;

sealed class OwnerSelect
{
    public bool Distinct;
    public List<(OwnerExpression Expression, string? Name)> Items = [];
    public List<OwnerJoin> Joins = [];
    public OwnerExpression? Where, Having;
    public List<OwnerExpression> Group = [];
    public List<OwnerSource> From = [];
    public OwnerSelect? Outer;
    public List<(OwnerExpression Condition, OwnerSource? OnlyFor)> Conjuncts = [];
    public bool Aggregates;
}
