namespace Agni.Semantics;

public sealed record OwnerTable(string Name, IReadOnlyList<DescribedColumn> Fields, bool View = false)
{
    internal IEnumerable<string> Columns => Fields.Select(column => column.Name);
}
