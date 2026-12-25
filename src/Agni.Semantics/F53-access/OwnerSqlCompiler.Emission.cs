namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private string Quote(string name) => engine == DatabaseEngine.SqlServer ? "[" + name.Replace("]", "]]", StringComparison.Ordinal) + "]" : "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    private static string ParameterMarker(string marker) => marker == "$owner" ? "@owner" : "@p" + marker[1..];
    private string Emit(OwnerQuery query, OwnerSelect? outer)
    {
        var parts = new List<string>();
        foreach (var branch in query.Branches)
        {
            branch.Outer = outer;
            parts.Add(Emit(branch));
        }

        if (query.Branches.Any(branch => branch.Items.Count != query.Branches[0].Items.Count))
        {
            throw new OwnerSqlRefusal("Return the same number of columns from each select.");
        }

        for (int column = 0; column < query.Branches[0].Items.Count; column++)
        {
            CommonType(query.Branches.Select(branch => branch.Items[column].Expression));
        }

        var statement = string.Join($" {query.Operation} ", parts);
        var first = query.Branches[0];
        var order = new List<string>();
        foreach (var(expression, descending)in query.Order)
        {
            var usesOutput = expression.Kind == "column" && expression.Qualifier is null && first.Items.Count(index => index.Name == expression.Text) == 1;
            if (query.Branches.Count > 1 && !usesOutput)
            {
                throw new OwnerSqlRefusal("Order a combined select by the name of a returned column.");
            }

            order.Add((usesOutput ? Quote(expression.Text) : Emit(expression, first)) + (descending ? " desc" : ""));
        }

        if (order.Count > 0)
        {
            statement += " order by " + string.Join(", ", order);
        }

        if (query.Limit is not null)
        {
            string AmountSql(OwnerExpression amount)
            {
                string value = Emit(amount, null);
                RequireType(amount, "Int");
                return value;
            }

            statement += engine == DatabaseEngine.SqlServer ? (order.Count == 0 ? " order by (select null)" : "") + $" offset {(query.Offset is null ? "0" : AmountSql(query.Offset))} rows fetch next {AmountSql(query.Limit)} rows only" : $" limit {AmountSql(query.Limit)}" + (query.Offset is null ? "" : $" offset {AmountSql(query.Offset)}");
        }

        return statement;
    }

    private string Emit(OwnerSelect branch)
    {
        all.Add(branch);
        var from = "";
        foreach (var join in branch.Joins)
        {
            if (branch.From.Any(source => source.Alias == join.Alias))
            {
                throw new OwnerSqlRefusal($"Give each table a distinct name. Rename one use of {join.Alias} with as.");
            }

            if (join.Alias != join.Name && rules.ContainsKey(join.Alias))
            {
                throw new OwnerSqlRefusal($"Choose an alias other than {join.Alias}, which names another table.");
            }

            var sql = $"agni_{++number}";
            OwnerSource source;
            string text;
            if (join.Query is not null || named.ContainsKey(join.Name))
            {
                var query = join.Query ?? Copy(join.Name);
                text = $"({Emit(query, null)})";
                source = new(join.Alias, null, query, sql);
                query.Names();
            }
            else
            {
                var table = Find(join.Name);
                string filter = AutomaticFilter(table, false);
                text = filter.Length == 0 ? Quote(table.Name) : ReadFilteredTable(table, filter);
                source = new(join.Alias, Visible(table), null, sql);
            }

            branch.From.Add(source);
            from += (join.JoinType == "" ? " from " : $" {join.JoinType} ") + $"{text} as {Quote(sql)}";
            if (join.On is not null)
            {
                from += " on " + Predicate(join.On, branch);
                RecordConjuncts(join.On, join.JoinType == "left join" ? source : null, branch);
            }
        }

        var items = new List<(OwnerExpression, string? )>();
        foreach (var(expression, name)in branch.Items)
        {
            if (expression.Kind != "star")
            {
                items.Add((expression, name));
                continue;
            }

            var sources = expression.Qualifier is null ? branch.From : branch.From.Where(source => source.Alias == expression.Qualifier).ToList();
            if (sources.Count == 0)
            {
                throw new OwnerSqlRefusal("Use * with a table listed in from, or name the columns to return.");
            }

            foreach (var source in sources)
            {
                foreach (var column in source.Columns)
                {
                    items.Add((new("column", column.ToLowerInvariant()) { Qualifier = source.Alias }, column.ToLowerInvariant()));
                }
            }
        }

        branch.Items = items;
        var list = string.Join(", ", items.Select(index => Emit(index.Item1, branch) + (index.Item2 is null ? "" : " as " + Quote(index.Item2))));
        var statement = $"select {(branch.Distinct ? "distinct " : "")}{list}{from}";
        if (branch.Where is not null)
        {
            statement += " where " + Predicate(branch.Where, branch);
            RecordConjuncts(branch.Where, null, branch);
        }
        else if (from != "")
        {
            statement += " where (1 = 1)";
        }

        if (branch.Group.Count > 0)
        {
            statement += " group by " + string.Join(", ", branch.Group.Select(groupColumn => Emit(groupColumn, branch)));
        }

        if (branch.Having is not null)
        {
            statement += " having " + Predicate(branch.Having, branch);
        }

        return statement;
    }

    private string ReadFilteredTable(OwnerTable table, string filter)
    {
        string top = risky && engine == DatabaseEngine.SqlServer ? "top (9223372036854775807) " : "";
        string tail = risky ? engine switch
        {
            DatabaseEngine.Sqlite => " limit -1",
            DatabaseEngine.Postgres => " offset 0",
            _ => "",
        } : "";
        string columns = string.Join(", ", Visible(table).Columns.Select(Quote));
        return $"(select {top}{columns} from {Quote(table.Name)} where {filter}{tail})";
    }

    private OwnerQuery Copy(string name)
    {
        used.Add(name);
        if (++number > 500)
        {
            throw new OwnerSqlRefusal("Split this long command into smaller commands.");
        }

        return Clone(named[name]);
    }

    private static OwnerQuery Clone(OwnerQuery query) => new()
    {
        Operation = query.Operation,
        Limit = query.Limit,
        Offset = query.Offset,
        Order = query.Order.Select(orderItem => (Clone(orderItem.Expression)!, orderItem.Descending)).ToList(),
        Branches = query.Branches.Select(branch => new OwnerSelect { Distinct = branch.Distinct, Items = branch.Items.Select(index => (Clone(index.Expression)!, index.Name)).ToList(), Joins = branch.Joins.Select(join => join with { Query = join.Query is null ? null : Clone(join.Query), On = Clone(join.On) }).ToList(), Where = Clone(branch.Where), Having = Clone(branch.Having), Group = branch.Group.Select(groupColumn => Clone(groupColumn)!).ToList() }).ToList()
    };
    private static OwnerExpression? Clone(OwnerExpression? name) => name is null ? null : new(name.Kind, name.Text, [.. name.Operands.Select(table => Clone(table)!)])
    {
        Qualifier = name.Qualifier,
        Query = name.Query is null ? null : Clone(name.Query)
    };
    private OwnerTable Find(string name)
    {
        if (name.StartsWith("agni_", StringComparison.OrdinalIgnoreCase))
        {
            throw new OwnerSqlRefusal($"Use an application table in place of the framework table {name}.");
        }

        if (!known.TryGetValue(name, out var table))
        {
            throw new OwnerSqlRefusal($"Use a table from the saved database structure, or save the structure again to include {name}.");
        }

        Seen?.Add(table.Name);

        if (!rules.ContainsKey(name))
        {
            throw new OwnerSqlRefusal($"Declare {name} as owned, through or shared before using it.");
        }

        if (table.View)
        {
            throw StructureProblem($"Use a base table in place of the view {name}.");
        }

        return table;
    }

    private string Emit(OwnerExpression expression, OwnerSelect? branch)
    {
        string sql = EmitExpression(expression, branch);
        expression.Type = ExpressionType(expression);
        return sql;
    }

    private string EmitExpression(OwnerExpression expression, OwnerSelect? branch)
    {
        string Child(int index) => Emit(expression.Operands[index], branch);
        switch (expression.Kind)
        {
            case "number":
                return expression.Text;
            case "text":
                return (engine == DatabaseEngine.SqlServer ? "N'" : "'") + expression.Text.Replace("'", "''") + "'";
            case "param":
                return ParameterMarker(expression.Text);
            case "nothing":
                return "null";
            case "bool":
                return engine == DatabaseEngine.Postgres ? expression.Text : expression.Text == "true" ? "1" : "0";
            case "cast":
                return $"cast({Child(0)} as {(expression.Text != "text" ? expression.Text : engine == DatabaseEngine.SqlServer ? "nvarchar(4000)" : "text")})";
            case "column":
                return Column(expression, branch);
            case "or" or "and":
                return $"({Predicate(expression.Operands[0], branch)} {expression.Text} {Predicate(expression.Operands[1], branch)})";
            case "compare":
                return $"({Child(0)} {expression.Text} {Child(1)}{(expression.Text == "like" && engine == DatabaseEngine.Postgres ? " escape ''" : "")})";
            case "math":
                return expression.Text is "/" or "%" ? $"({Child(0)} {expression.Text} nullif({Child(1)}, 0))" : expression.Text == "||" && engine == DatabaseEngine.SqlServer ? $"({Child(0)} + {Child(1)})" : $"({Child(0)} {expression.Text} {Child(1)})";
            case "not":
                return $"(not {Predicate(expression.Operands[0], branch)})";
            case "minus":
                return $"(- {Child(0)})";
            case "null":
                return $"({Child(0)} {expression.Text})";
            case "between":
                return $"({Child(0)} between {Child(1)} and {Child(2)})";
            case "list":
                return $"({Child(0)} in ({string.Join(", ", expression.Operands.Skip(1).Select(table => Emit(table, branch)))}))";
            case "in":
                var left = Child(0);
                RequireSingleColumn(expression.Query!);
                return $"({left} in ({Emit(expression.Query!, branch)}))";
            case "exists":
                return $"(exists ({Emit(expression.Query!, branch)}))";
            case "select":
                RequireSingleColumn(expression.Query!);
                string subquery = Emit(expression.Query!, branch);
                expression.ValueSources = [.. expression.Query!.Branches.Select(result => result.Items[0].Expression)];
                return $"({subquery})";
            case "case":
                var statement = "(case";
                var index = 0;
                for (; index + 1 < expression.Operands.Length; index += 2)
                {
                    statement += $" when {Predicate(expression.Operands[index], branch)} then {Child(index + 1)}";
                }

                if (index < expression.Operands.Length)
                {
                    statement += $" else {Child(index)}";
                }

                return statement + " end)";
            case "call":
                var distinct = expression.Text.EndsWith(" distinct");
                var name = distinct ? expression.Text[.. ^9] : expression.Text;
                if (Totals.Contains(name))
                {
                    if (branch is null)
                    {
                        throw new OwnerSqlRefusal($"Use {name} in a select, then use its returned value here.");
                    }

                    for (var ancestor = branch; ancestor is not null; ancestor = ancestor.Outer)
                    {
                        ancestor.Aggregates = true;
                    }
                }

                if (name == "length" && engine == DatabaseEngine.SqlServer)
                {
                    name = "len";
                }

                if (engine == DatabaseEngine.Postgres && name is not ("coalesce" or "nullif"))
                {
                    name = "pg_catalog." + (name == "trim" ? "btrim" : name);
                }

                return $"{name}({(distinct ? "distinct " : "")}{(expression.Operands.Length == 0 ? "*" : string.Join(", ", expression.Operands.Select(table => Emit(table, branch))))})";
            default:
                throw new OwnerSqlRefusal($"Use a supported expression such as a column, value or comparison here.");
        }
    }

    private static void RequireSingleColumn(OwnerQuery query)
    {
        if (query.Branches.Any(branch => branch.Items.Count != 1 || branch.Items[0].Expression.Kind == "star"))
        {
            throw new OwnerSqlRefusal("Return exactly one named or written column from this inner select.");
        }
    }

    private string Column(OwnerExpression expression, OwnerSelect? branch)
    {
        for (var statement = branch; statement is not null; statement = statement.Outer)
        {
            var hits = statement.From.Where(source => (expression.Qualifier is null || source.Alias == expression.Qualifier) && (expression.Qualifier is not null || source.Columns.Contains(expression.Text, StringComparer.OrdinalIgnoreCase))).ToList();
            if (hits.Count == 0)
            {
                continue;
            }

            if (hits.Count > 1)
            {
                throw new OwnerSqlRefusal($"{expression.Text} is in more than one table; write the table in front");
            }

            var real = hits[0].Columns.FirstOrDefault(column => column.Equals(expression.Text, StringComparison.OrdinalIgnoreCase)) ?? throw new OwnerSqlRefusal($"Use a column listed for {expression.Qualifier} in place of {expression.Text}.");
            expression.From = hits[0];
            expression.Column = real;
            if (expression.From.Table is { } table)
            {
                expression.Type = ColumnType(table, real);
            }
            else
            {
                OwnerQuery query = expression.From.Query!;
                int index = query.Names().IndexOf(real);
                expression.ValueSources = [.. query.Branches.Select(result => result.Items[index].Expression)];
                expression.Type = CommonType(expression.ValueSources);
            }
            return $"{Quote(hits[0].Sql)}.{Quote(real)}";
        }

        throw new OwnerSqlRefusal(expression.Qualifier is null ? $"Use a column from a table in this select in place of {expression.Text}." : $"Qualify {expression.Text} with a table or alias in this select.");
    }
}
