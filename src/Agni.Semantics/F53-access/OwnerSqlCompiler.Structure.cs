namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private void ReadStructure(OwnerDatabaseStructure structure, IReadOnlyList<OwnerRule> declarations)
    {
        if (!Enum.IsDefined(engine))
        {
            throw StructureProblem("Choose SQLite, PostgreSQL or SQL Server.");
        }

        foreach (OwnerTable table in structure.Tables)
        {
            if (string.IsNullOrWhiteSpace(table.Name) || table.Name.Contains('\0') || !known.TryAdd(table.Name, table))
            {
                throw StructureProblem($"Give each saved table a valid, distinct name. Check {table.Name}.");
            }

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (DescribedColumn field in table.Fields)
            {
                if (string.IsNullOrWhiteSpace(field.Name) || field.Name.Contains('\0') || !names.Add(field.Name))
                {
                    throw StructureProblem($"Give each saved column of {table.Name} a valid, distinct name. Check {field.Name}.");
                }
            }
        }

        foreach (OwnerRule rule in declarations)
        {
            if (rule is not (OwnedTable or SharedTable or ThroughTable) || !rules.TryAdd(rule.Table, rule))
            {
                throw StructureProblem($"Declare one owned, through or shared rule for {rule.Table}.");
            }
        }

        foreach (OwnerRule rule in rules.Values)
        {
            OwnerTable table = Find(rule.Table);
            if (Company(table) is { } companyColumn)
            {
                ExpectWholeNumber("@company", table, companyColumn);
            }

            if (rule is OwnedTable owned)
            {
                ExpectWholeNumber("@owner", table, Real(table, owned.Column));
                if (Same(owned.Column, company ?? ""))
                {
                    throw StructureProblem($"Use separate owner and company columns on {table.Name}.");
                }
            }
            else if (rule is ThroughTable link)
            {
                OwnerTable parent = Find(link.Parent);
                string childType = ColumnType(table, Real(table, link.Column));
                string parentType = ColumnType(parent, Real(parent, link.ParentColumn));
                if (childType != parentType || !structure.ForeignKeys.Any(key => Same(key.Table, link.Table) && Same(key.Parent, link.Parent) && key.Columns is [var from] && Same(from, link.Column) && key.ParentColumns is [var to] && Same(to, link.ParentColumn)))
                {
                    throw StructureProblem($"Add a foreign key from {link.Table}.{link.Column} to {link.Parent}.{link.ParentColumn} with matching column types, and save the database structure again.");
                }

                if (childType != "Int")
                {
                    throw StructureProblem($"Use whole-number columns for the foreign key on {link.Table}. The saved structure does not describe comparison rules for other key types.");
                }

                if (Same(link.Column, company ?? "") || Same(link.ParentColumn, company ?? ""))
                {
                    throw StructureProblem($"Use a separate foreign key for the through rule on {link.Table}.");
                }

                var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                OwnerRule? ancestor = link;
                while (ancestor is ThroughTable next)
                {
                    if (!visited.Add(next.Table) || visited.Count > 20 || !rules.TryGetValue(next.Parent, out ancestor))
                    {
                        throw StructureProblem($"Make the through rules for {link.Table} lead to an owned table within 20 links.");
                    }
                }

                if (ancestor is not OwnedTable)
                {
                    throw StructureProblem($"Make the through rule for {link.Table} lead to an owned table.");
                }
            }
        }
    }

    private void ExpectWholeNumber(string marker, OwnerTable table, string column)
    {
        if (ColumnType(table, column) != "Int")
        {
            throw StructureProblem($"Use a whole-number column for {table.Name}.{column}, and save the database structure again. Text can match another person's value that differs in letter case.");
        }

        ExpectParameter(marker, "Int");
    }

    private static OwnerSqlRefusal StructureProblem(string message) => new(message, "AGNI3861");
}
