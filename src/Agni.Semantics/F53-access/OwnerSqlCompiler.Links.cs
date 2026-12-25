namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private void CheckLinks(OwnerTable table, List<(string Column, OwnerExpression Value, OwnerSelect? Scope)> written)
    {
        foreach (OwnerForeignKey link in structure.ForeignKeys.Where(link => Same(link.Table, table.Name)))
        {
            List<(string Parent, string Column, OwnerExpression Value, OwnerSelect? Scope)> values = [];
            for (int index = 0; index < link.Columns.Count; index++)
            {
                foreach (var (column, value, scope) in written.Where(item => Same(item.Column, link.Columns[index])))
                {
                    values.Add((link.ParentColumns[index], column, value, scope));
                }
            }

            if (values.Count == 0 || values.Any(item => item.Value.Kind == "nothing") || !NeedsGuardedValue(link.Parent))
            {
                continue;
            }

            bool allowRole = !rules.TryGetValue(link.Parent, out OwnerRule? parent) || parent is SharedTable || Free(parent, change: false);
            bool guarded = parent is not null && values.TrueForAll(item =>
                Key(item.Value, new ThroughTable(table.Name, item.Column, link.Parent, item.Parent), item.Scope, allowRole));
            bool together = values.Count == 1 && link.Columns.Count(column => !Same(column, company ?? "")) == 1
                || values.Count > 1 && values.TrueForAll(item => item.Value.Kind == "column" && ReferenceEquals(item.Value.From, values[0].Value.From));
            if (guarded && together)
            {
                continue;
            }

            string filled = string.Join(" and ", values.Select(item => item.Column).Distinct(StringComparer.OrdinalIgnoreCase));
            throw new OwnerSqlRefusal(parent is null
                ? $"Fill {filled} with null, or declare {link.Parent} as owned, through or shared."
                : $"Fill {filled} with null or with {GuardedExample(parent, values[0].Parent, allowRole)}. It points to a row of {link.Parent}.");
        }
    }

    private bool NeedsGuardedValue(string parentName)
    {
        if (!rules.TryGetValue(parentName, out OwnerRule? parent))
        {
            return true;
        }

        return Company(known[parent.Table]) is not null || parent is not SharedTable && !Free(parent, change: false);
    }

    private string GuardedExample(OwnerRule parent, string column, bool allowRole) =>
        $"(select {column} from {parent.Table} where {column} = $1{(allowRole ? "" : " and " + GuardExample(parent))})";

    private string GuardExample(OwnerRule rule) => rule switch
    {
        OwnedTable owned => $"{owned.Column} = $owner",
        ThroughTable link => $"{link.Column} in (select {link.ParentColumn} from {link.Parent} where {GuardExample(rules[link.Parent])})",
        _ => "",
    };
}
