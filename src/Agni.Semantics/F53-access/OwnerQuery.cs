namespace Agni.Semantics;

sealed class OwnerQuery
{
    public List<OwnerSelect> Branches = [];
    public string Operation = "";
    public List<(OwnerExpression Expression, bool Descending)> Order = [];
    public OwnerExpression? Limit, Offset;
    public List<string> Names()
    {
        var n = Branches[0].Items.Select(x => x.Name ?? throw new OwnerSqlRefusal("Give every expression returned by this inner select a name with as.")).ToList();
        if (n.Distinct().Count() != n.Count)
        {
            throw new OwnerSqlRefusal("Give each column of this inner select a distinct name with as.");
        }

        return n;
    }
}
