namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private void NoOwnerColumn(OwnerTable table, string column)
    {
        var rule = rules[table.Name];
        if (rule is OwnedTable owned && Same(owned.Column, column) || rule is ThroughTable link && Same(link.Column, column) || rules.Values.OfType<ThroughTable>().Any(x => Same(x.Parent, table.Name) && Same(x.ParentColumn, column)))
        {
            throw new OwnerSqlRefusal($"Leave {column} out of set. It identifies who owns the row.");
        }
    }

    private string? Company(OwnerTable table)
    {
        if (company is null)
        {
            return null;
        }

        string? column = table.Columns.FirstOrDefault(column => Same(column, company));
        if (column is null && rules[table.Name] is not SharedTable)
        {
            throw StructureProblem($"Add the company column {company} to {table.Name} and save the database structure again.");
        }

        return column;
    }

    private OwnerTable Visible(OwnerTable table) => Company(table) is { } hidden
        ? table with { Fields = [.. table.Fields.Where(column => !Same(column.Name, hidden))] }
        : table;

    private string ReturnedColumn(OwnerTable table, string name)
    {
        if (Company(table) is { } hidden && Same(hidden, name))
        {
            throw new OwnerSqlRefusal($"Leave {hidden} out of the returned columns. It is filled in by the framework.");
        }

        return Quote(Real(table, name));
    }

    private static string Real(OwnerTable table, string column) => table.Columns.FirstOrDefault(x => Same(x, column)) ?? throw new OwnerSqlRefusal($"Use a saved column of {table.Name} in place of {column}.");
    private string Back(OwnerTable table, params string[] allowed)
    {
        var tail = new List<string>();
        do
        {
            string column, query = "";
            if (engine == DatabaseEngine.SqlServer)
            {
                if (!allowed.Any(a => Is(a)))
                {
                    throw new OwnerSqlRefusal($"Write {allowed[0]}. in front of the column.");
                }

                query = tokens[position++].Text;
                Need(".");
            }

            column = Name();
            if (Is("."))
            {
                position++;
                if (!Same(column, table.Name))
                {
                    throw new OwnerSqlRefusal($"Qualify the returned column with the target table name, or give the column alone.");
                }

                column = Name();
            }

            var name = Take("as") ? Name() : column;
            tail.Add($"{(query == "" ? "" : query + ".")}{ReturnedColumn(table, column)} as {Quote(name)}");
        }
        while (Take(","));
        return string.Join(", ", tail);
    }

    private (string Middle, string Last) End(OwnerTable table, string output, string old)
    {
        if (!Take("returning"))
        {
            return (output, "");
        }

        if (output != "")
        {
            throw new OwnerSqlRefusal("Use either output or returning for this command.");
        }

        if (engine != DatabaseEngine.SqlServer)
        {
            return ("", " returning " + Back(table));
        }

        var tail = new List<string>();
        do
        {
            var column = Name();
            if (Take("."))
            {
                if (!Same(column, table.Name))
                {
                    throw new OwnerSqlRefusal($"Qualify the returned column with the target table name, or give the column alone.");
                }

                column = Name();
            }

            var names = Take("as") ? Name() : column;
            tail.Add($"{old}.{ReturnedColumn(table, column)} as {Quote(names)}");
        }
        while (Take(","));
        return (" output " + string.Join(", ", tail), "");
    }

    private string Output(OwnerTable table, params string[] allowed)
    {
        if (!Is("output"))
        {
            return "";
        }

        if (engine != DatabaseEngine.SqlServer)
        {
            throw new OwnerSqlRefusal("Write returning to get columns back on this database.");
        }

        position++;
        return " output " + Back(table, allowed);
    }

    private OwnerSelect Target(OwnerTable table, string sql)
    {
        var branch = new OwnerSelect();
        branch.From.Add(new(table.Name.ToLowerInvariant(), Visible(table), null, sql));
        return branch;
    }

    private string Where(OwnerSelect branch, string filter, bool filtered)
    {
        if (!Take("where"))
        {
            throw new OwnerSqlRefusal("Add where and a condition to choose which rows to change.");
        }

        branch.Where = Expr();
        if (filter != "" && !Plain(branch.Where))
        {
            throw new OwnerSqlRefusal("Use plain comparisons in the change condition. Look up the rows first with a select.");
        }

        bool earlier = unsafeNumbers;
        unsafeNumbers = false;
        string condition = Predicate(branch.Where, branch);
        if (unsafeNumbers && filter != "" && engine == DatabaseEngine.Postgres)
        {
            throw new OwnerSqlRefusal("Compare a decimal column with a decimal value in the change condition. Look up the rows first with a select.");
        }

        unsafeNumbers |= earlier;
        RecordConjuncts(branch.Where, null, branch);
        return filter == "" || filtered ? $" where {condition}" : $" where {filter} and {condition}";
    }

    private bool FiltersFirst(string filter, IEnumerable<OwnerExpression> values) =>
        engine == DatabaseEngine.SqlServer && filter != ""
        && (alwaysBarrier || values.Any(value => value.Kind is not ("param" or "number" or "text" or "nothing" or "bool")));

    private string FilteredTarget(OwnerTable table, string filter) => $"with {Quote("agni_0")} as {ReadFilteredTable(table, filter)} ";

    private string AutomaticFilter(OwnerTable table, bool change)
    {
        OwnerRule rule = rules[table.Name];
        bool ownRows = rule is not SharedTable && !(change ? FreeToAlter(rule) : Free(rule, change: false)) && (access.SignedIn || access.Roles.Count > 0) && !access.Public && access.Keys.Count == 0;
        return RowFilter(table, rule, ownRows);
    }

    private string RowFilter(OwnerTable table, OwnerRule rule, bool ownRows)
    {
        List<string> filters = [];
        if (Company(table) is { } companyColumn)
        {
            filters.Add($"({Quote(table.Name)}.{Quote(companyColumn)} = @company)");
        }

        if (rule is OwnedTable owned && ownRows)
        {
            filters.Add($"({Quote(table.Name)}.{Quote(Real(table, owned.Column))} = @owner)");
        }

        if (rule is ThroughTable link && (ownRows || company is not null))
        {
            OwnerTable parent = known[link.Parent];
            string parentFilter = RowFilter(parent, rules[parent.Name], ownRows);
            filters.Add($"({Quote(table.Name)}.{Quote(Real(table, link.Column))} in (select {Quote(Real(parent, link.ParentColumn))} from {Quote(parent.Name)} where {parentFilter}))");
        }

        return string.Join(" and ", filters);
    }

    private static bool Plain(OwnerQuery query, bool top) =>
        (top || query.Limit is null)
        && query.Order.All(order => Plain(order.Expression))
        && query.Branches.All(branch => branch.Items.All(item => Plain(item.Expression))
            && (branch.Where is null || Plain(branch.Where))
            && branch.Having is null
            && branch.Joins.All(join => (join.On is null || Plain(join.On)) && (join.Query is null || Plain(join.Query, false))));

    private static bool Plain(OwnerExpression expression)
    {
        bool harmless = expression.Kind switch
        {
            "column" or "param" or "number" or "text" or "nothing" or "bool" or "star" => true,
            "or" or "and" or "not" or "null" or "between" or "list" => true,
            "cast" => expression.Text == "text",
            "compare" => expression.Text != "like",
            "call" => expression.Text is "count" or "min" or "max",
            "in" or "exists" => Plain(expression.Query!, false),
            _ => false,
        };
        return harmless && expression.Operands.All(Plain);
    }

    private string Update()
    {
        var table = Find(Name());
        if (!Take("set"))
        {
            throw new OwnerSqlRefusal("Write set after the table.");
        }

        var assignments = new List<(string Column, OwnerExpression Value)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        do
        {
            var column = Real(table, Name());
            NoOwnerColumn(table, column);
            if (!seen.Add(column))
            {
                throw new OwnerSqlRefusal($"Give {column} a value only once.");
            }

            if (Company(table) is { } companyColumn && Same(column, companyColumn))
            {
                throw new OwnerSqlRefusal($"Leave {column} out of the change. It is filled in by the framework.");
            }

            Need("=");
            assignments.Add((column, Expr()));
        }
        while (Take(","));
        string filter = AutomaticFilter(table, change: true);
        bool filtered = FiltersFirst(filter, assignments.Select(assignment => assignment.Value));
        string target = filtered ? "agni_0" : table.Name;
        OwnerSelect branch = Target(table, target);
        string set = string.Join(", ", assignments.Select(assignment => $"{Quote(assignment.Column)} = {WriteValue(assignment.Value, branch, table, assignment.Column)}"));
        CheckLinks(table, [.. assignments.Select(assignment => (assignment.Column, assignment.Value, (OwnerSelect?)branch))]);
        var output = Output(table, "inserted", "deleted");
        var where = Where(branch, filter, filtered);
        var (outputClause, tail) = End(table, output, "inserted");
        Prove(branch, true);
        return $"{(filtered ? FilteredTarget(table, filter) : "")}update {Quote(target)} set {set}{outputClause}{where}{tail}";
    }

    private string Delete()
    {
        Need("from");
        var table = Find(Name());
        string filter = AutomaticFilter(table, change: true);
        bool filtered = FiltersFirst(filter, []);
        string target = filtered ? "agni_0" : table.Name;
        OwnerSelect branch = Target(table, target);
        var output = Output(table, "deleted");
        var where = Where(branch, filter, filtered);
        var (outputClause, tail) = End(table, output, "deleted");
        Prove(branch, true);
        return $"{(filtered ? FilteredTarget(table, filter) : "")}delete from {Quote(target)}{outputClause}{where}{tail}";
    }

    private string Insert()
    {
        Need("into");
        var table = Find(Name());
        Need("(");
        var columns = new List<string>();
        do
        {
            columns.Add(Real(table, Name()));
        }
        while (Take(","));
        Need(")");
        if (columns.Distinct().Count() != columns.Count)
        {
            throw new OwnerSqlRefusal("List each insert column once.");
        }

        var rule = rules[table.Name];
        var ownershipColumn = rule switch
        {
            OwnedTable owned => owned.Column,
            ThroughTable link => link.Column,
            _ => null
        };
        if (ownershipColumn is not null && Free(rule, true) && !(rule is ThroughTable && Company(table) is not null))
        {
            ownershipColumn = null;
        }

        var place = ownershipColumn is null ? -1 : columns.FindIndex(column => Same(column, ownershipColumn));
        if (ownershipColumn is not null && place < 0)
        {
            throw new OwnerSqlRefusal($"Include {ownershipColumn} in the insert column list.");
        }

        var checks = new List<(OwnerExpression, OwnerSelect? )>();
        var written = new List<List<(string Column, OwnerExpression Value, OwnerSelect? Scope)>>();
        var company = Company(table);
        if (company is not null && columns.Any(column => Same(column, company)))
        {
            throw new OwnerSqlRefusal($"Leave {company} out of the insert. It is filled in by the framework.");
        }

        var output = Output(table, "inserted");
        var statement = "";
        if (Take("values"))
        {
            var rows = new List<string>();
            do
            {
                Need("(");
                var values = new List<OwnerExpression>();
                do
                {
                    values.Add(Expr());
                }
                while (Take(","));
                Need(")");
                if (values.Count != columns.Count)
                {
                    throw new OwnerSqlRefusal("Give one value for every insert column.");
                }

                rows.Add($"({string.Join(", ", values.Select((value, index) => WriteValue(value, null, table, columns[index])))}{(company is null ? "" : ", @company")})");
                written.Add([.. columns.Select((column, index) => (column, values[index], (OwnerSelect?)null))]);
                if (ownershipColumn is not null)
                {
                    checks.Add((values[place], null));
                }
            }
            while (Take(","));
            statement += " values " + string.Join(", ", rows);
        }
        else
        {
            var query = ParseQuery();
            if (company is not null && query.Branches[0].Items is var items && items.Count == columns.Count)
            {
                for (var index = 0; index < items.Count; index++)
                {
                    if (items[index].Expression.Kind != "star")
                    {
                        items[index] = (items[index].Expression, columns[index].ToLowerInvariant());
                    }
                }
            }

            var inner = Emit(query, null);
            if (company is not null)
            {
                var names = query.Names();
                inner = $"select {string.Join(", ", names.Select(Quote))}, @company from ({inner}) as {Quote("agni_0")} where (1 = 1)";
            }

            statement += " " + inner;
            if (query.Branches[0].Items.Count != columns.Count)
            {
                throw new OwnerSqlRefusal("Give one value for every insert column.");
            }

            foreach (var branch in query.Branches)
            {
                for (int column = 0; column < columns.Count; column++)
                {
                    RequireStored(branch.Items[column].Expression, ColumnType(table, columns[column]), columns[column]);
                }

                written.Add([.. columns.Select((column, index) => (column, branch.Items[index].Expression, (OwnerSelect?)branch))]);

                if (ownershipColumn is not null)
                {
                    checks.Add((branch.Items[place].Expression, branch));
                }
            }
        }

        foreach (var(expression, branch)in checks)
        {
            if (rule is OwnedTable ? !IsOwner(expression) : !Key(expression, (ThroughTable)rule, branch, Free(rule, true)))
            {
                throw new OwnerSqlRefusal(rule is OwnedTable ? $"Put $owner in {ownershipColumn} for every inserted row." : $"Fill {ownershipColumn} from a guarded select of the parent key.");
            }
        }

        foreach (var row in written)
        {
            CheckLinks(table, row);
        }

        if (Take("on"))
        {
            if (rule is not SharedTable || company is not null)
            {
                throw new OwnerSqlRefusal($"Remove on conflict. On {table.Name} it can reveal a value that another person already uses.");
            }

            if (engine == DatabaseEngine.SqlServer)
            {
                throw new OwnerSqlRefusal("Remove on conflict for SQL Server.");
            }

            Need("conflict");
            statement += " on conflict";
            if (Take("("))
            {
                var column = new List<string>();
                do
                {
                    column.Add(Quote(Real(table, Name())));
                }
                while (Take(","));
                Need(")");
                statement += $" ({string.Join(", ", column)})";
            }

            Need("do");
            Need("nothing");
            statement += " do nothing";
        }

        var (outputClause, tail) = End(table, output, "inserted");
        if (outputClause + tail != "" && rule is not SharedTable && Free(rule, change: true) && !Free(rule, change: false))
        {
            throw new OwnerSqlRefusal($"Leave out returning, or give the role read access to {table.Name} as well.");
        }

        return $"insert into {Quote(table.Name)} ({string.Join(", ", columns.Select(Quote))}{(company is null ? "" : ", " + Quote(company))}){outputClause}{statement}{tail}";
    }
}
