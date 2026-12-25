namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private OwnerQuery ParseQuery()
    {
        Deeper();
        var query = new OwnerQuery();
        query.Branches.Add(ParseBranch());
        while (Is("union") || Is("intersect") || Is("except"))
        {
            var operation = tokens[position++].Text;
            if (Take("all"))
            {
                operation = operation == "union" ? "union all" : throw new OwnerSqlRefusal("Write union all, or use intersect or except without all.");
            }

            if (query.Operation != "" && query.Operation != operation)
            {
                throw new OwnerSqlRefusal("Use one of union, intersect or except between the selects at this level.");
            }

            query.Operation = operation;
            query.Branches.Add(ParseBranch());
        }

        if (Take("order"))
        {
            Need("by");
            do
            {
                var expression = Expr();
                if (expression.Kind is "number" or "text" or "param")
                {
                    throw new OwnerSqlRefusal("Write a column name after order by.");
                }

                var descending = Take("desc");
                if (!descending)
                {
                    Take("asc");
                }

                query.Order.Add((expression, descending));
            }
            while (Take(","));
        }

        if (Take("limit"))
        {
            query.Limit = Amount();
            if (Take("offset"))
            {
                query.Offset = Amount();
            }
        }

        depth--;
        return query;
    }

    private OwnerExpression Amount() => tokens[position].Kind == OwnerTokenKind.Number && !tokens[position].Text.Contains('.') ? new("number", tokens[position++].Text) : tokens[position].Kind == OwnerTokenKind.ParameterMarker && tokens[position].Text != "$owner" ? new("param", tokens[position++].Text) : throw new OwnerSqlRefusal("Give limit and offset a whole number or a value such as $1.");
    private OwnerSelect ParseBranch()
    {
        Need("select");
        var branch = new OwnerSelect
        {
            Distinct = Take("distinct")
        };
        do
        {
            if (Take("*"))
            {
                branch.Items.Add((new("star"), null));
                continue;
            }

            if (IsName && Is(".", 1) && Is("*", 2))
            {
                branch.Items.Add((new("star") { Qualifier = Name() }, null));
                position += 2;
                continue;
            }

            var expression = Expr();
            string? name = expression.Kind == "column" ? expression.Text : null;
            if (Take("as"))
            {
                name = Name();
            }

            branch.Items.Add((expression, name));
        }
        while (Take(","));
        if (Take("from"))
        {
            branch.Joins.Add(ParseTable("", false));
            while (true)
            {
                if (Take(","))
                {
                    branch.Joins.Add(ParseTable("cross join", false));
                    continue;
                }

                if (Take("cross"))
                {
                    Need("join");
                    branch.Joins.Add(ParseTable("cross join", false));
                    continue;
                }

                if (Is("left"))
                {
                    position++;
                    Take("outer");
                    Need("join");
                    branch.Joins.Add(ParseTable("left join", true));
                    continue;
                }

                if (Is("inner") || Is("join"))
                {
                    Take("inner");
                    Need("join");
                    branch.Joins.Add(ParseTable("join", true));
                    continue;
                }

                break;
            }
        }

        if (Take("where"))
        {
            branch.Where = Expr();
        }

        if (Take("group"))
        {
            Need("by");
            do
            {
                var expression = Expr();
                if (expression.Kind != "column")
                {
                    throw new OwnerSqlRefusal("Write a column name after group by.");
                }

                branch.Group.Add(expression);
            }
            while (Take(","));
        }

        if (Take("having"))
        {
            branch.Having = Expr();
        }

        return branch;
    }

    private OwnerJoin ParseTable(string joinType, bool needsCondition)
    {
        string name = "";
        OwnerQuery? query = null;
        string alias;
        if (Take("("))
        {
            query = ParseQuery();
            Need(")");
            Take("as");
            alias = Name();
        }
        else
        {
            name = Name();
            if (Is("."))
            {
                throw new OwnerSqlRefusal("Write the saved table name without a schema prefix.");
            }

            alias = Take("as") || IsName ? Name() : name;
        }

        OwnerExpression? expression = null;
        if (needsCondition)
        {
            Need("on");
            expression = Expr();
        }

        return new(joinType, name, alias, query, expression);
    }

    private OwnerExpression Expr()
    {
        Deeper();
        var left = And();
        while (Take("or"))
        {
            left = new("or", "or", left, And());
        }

        depth--;
        return left;
    }

    private OwnerExpression And()
    {
        var left = Not();
        while (Take("and"))
        {
            left = new("and", "and", left, Not());
        }

        return left;
    }

    private OwnerExpression Not()
    {
        if (!Take("not"))
        {
            return Test();
        }

        Deeper();
        var left = Not();
        depth--;
        return new("not", "not", left);
    }

    private OwnerExpression Test()
    {
        var left = Sum();
        if (tokens[position].Kind == OwnerTokenKind.Symbol && tokens[position].Text is "=" or "<>" or "<" or ">" or "<=" or ">=")
        {
            var operation = tokens[position++].Text;
            return new("compare", operation, left, Sum());
        }

        if (Take("is"))
        {
            var isNotNull = Take("not");
            Need("null");
            return new("null", isNotNull ? "is not null" : "is null", left);
        }

        var negated = Is("not") && (Is("in", 1) || Is("between", 1) || Is("like", 1));
        if (negated)
        {
            position++;
        }

        OwnerExpression condition;
        if (Take("in"))
        {
            Need("(");
            if (Is("select"))
            {
                condition = new("in", "in", left)
                {
                    Query = ParseQuery()
                };
            }
            else
            {
                var arguments = new List<OwnerExpression>
                {
                    left
                };
                do
                {
                    arguments.Add(Sum());
                }
                while (Take(","));
                condition = arguments.Count == 2 ? new("compare", "=", left, arguments[1]) : new("list", "in", [.. arguments]);
            }

            Need(")");
        }
        else if (Take("between"))
        {
            var token = Sum();
            Need("and");
            condition = new("between", "between", left, token, Sum());
        }
        else if (Take("like"))
        {
            condition = new("compare", "like", left, Sum());
        }
        else
        {
            return left;
        }

        return negated ? new("not", "not", condition) : condition;
    }

    private OwnerExpression Sum()
    {
        var left = Times();
        while (Is("+") || Is("-") || Is("||"))
        {
            var operation = tokens[position++].Text;
            left = new("math", operation, left, Times());
        }

        return left;
    }

    private OwnerExpression Times()
    {
        var left = One();
        while (Is("*") || Is("/") || Is("%"))
        {
            var operation = tokens[position++].Text;
            left = new("math", operation, left, One());
        }

        return left;
    }

    private OwnerExpression One()
    {
        var token = tokens[position];
        if (Take("-"))
        {
            Deeper();
            var left = One();
            depth--;
            return new("minus", "-", left);
        }

        if (token.Kind is OwnerTokenKind.Number or OwnerTokenKind.Text)
        {
            position++;
            return new(token.Kind == OwnerTokenKind.Number ? "number" : "text", token.Text);
        }

        if (token.Kind == OwnerTokenKind.ParameterMarker)
        {
            if (token.Text == "$owner" && (access.Public || access.Keys.Count > 0 || !(access.SignedIn || access.Roles.Count > 0)))
            {
                throw new OwnerSqlRefusal("Require a signed-in person on every way into this route to use $owner.");
            }

            position++;
            return new("param", token.Text);
        }

        if (Take("null"))
        {
            return new("nothing");
        }

        if (Is("true") || Is("false"))
        {
            return new("bool", tokens[position++].Text);
        }

        if (Take("cast"))
        {
            Need("(");
            var value = One();
            if (value.Kind != "param")
            {
                throw new OwnerSqlRefusal("Cast a value marker such as $1.");
            }

            Need("as");
            var castType = Name();
            if (castType is not ("text" or "int" or "bigint"))
            {
                throw new OwnerSqlRefusal($"Use cast with text, int or bigint in place of {castType}.");
            }

            Need(")");
            return new("cast", castType, value);
        }

        if (Take("exists"))
        {
            Need("(");
            var query = ParseQuery();
            Need(")");
            return new("exists")
            {
                Query = query
            };
        }

        if (Take("case"))
        {
            var arguments = new List<OwnerExpression>();
            while (Take("when"))
            {
                arguments.Add(Expr());
                Need("then");
                arguments.Add(Expr());
            }

            if (arguments.Count == 0)
            {
                throw new OwnerSqlRefusal("Start the case expression with when and a condition.");
            }

            if (Take("else"))
            {
                arguments.Add(Expr());
            }

            Need("end");
            return new("case", "", [.. arguments]);
        }

        if (Take("("))
        {
            if (Is("select"))
            {
                var query = ParseQuery();
                Need(")");
                return new("select")
                {
                    Query = query
                };
            }

            var expression = Expr();
            Need(")");
            return expression;
        }

        if ((Is("inserted") || Is("deleted")) && Is(".", 1))
        {
            position += 2;
            return new("column", Name())
            {
                Qualifier = token.Text
            };
        }

        var quoted = token.Kind == OwnerTokenKind.Quoted;
        var name = Name();
        if (Is("("))
        {
            if (quoted || !Functions.TryGetValue(name, out var arity))
            {
                throw new OwnerSqlRefusal($"Use a supported function such as count, min, max or lower in place of {name}.");
            }

            position++;
            if (name == "count" && Take("*"))
            {
                Need(")");
                return new("call", name);
            }

            var distinct = Totals.Contains(name) && Take("distinct");
            var arguments = new List<OwnerExpression>();
            do
            {
                arguments.Add(Expr());
            }
            while (Take(","));
            Need(")");
            if (arguments.Count < arity.Min || arguments.Count > arity.Max)
            {
                throw new OwnerSqlRefusal($"Give {name} between {arity.Min} and {arity.Max} values.");
            }

            return new("call", distinct ? name + " distinct" : name, [.. arguments]);
        }

        return Take(".") ? new("column", Name())
        {
            Qualifier = name
        }

        : new("column", name);
    }
}
