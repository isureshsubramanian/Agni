namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private string ColumnType(OwnerTable table, string name)
    {
        DescribedColumn column = table.Fields.First(field => Same(field.Name, name));
        return OwnerColumnTypes.Read(engine, column.Type);
    }

    private static OwnerSqlRefusal TypeProblem(string message) => new(message, "AGNI3862");
    private void ExpectParameter(string name, string type)
    {
        if (parameterTypes.TryGetValue(name, out string? existing) && existing != type)
        {
            string written = name.StartsWith("@p", StringComparison.Ordinal) ? "$" + name[2..] : "$" + name[1..];
            throw TypeProblem($"Use {written} with one type. This command needs both {existing} and {type}.");
        }

        parameterTypes[name] = type;
    }

    private string Predicate(OwnerExpression expression, OwnerSelect? branch)
    {
        string sql = Emit(expression, branch);
        RequireType(expression, "Bool");
        return engine == DatabaseEngine.SqlServer && expression.Kind is "bool" or "param" or "column" or "call" or "case" or "select" or "nothing" ? $"({sql} = 1)" : sql;
    }

    private string? TypeOf(OwnerExpression expression) => expression.Kind == "param" ? parameterTypes.GetValueOrDefault(ParameterMarker(expression.Text)) : expression.Type;
    private void RequireType(OwnerExpression expression, string type, bool allowNumeric = false)
    {
        string? actual = TypeOf(expression);
        if (actual is not null)
        {
            if (actual != type && !(allowNumeric && OwnerColumnTypes.IsNumeric(type) && OwnerColumnTypes.IsNumeric(actual)))
            {
                throw TypeProblem($"Use a {type} value here. This expression has type {actual}. Compare or store values with matching types.");
            }

            return;
        }

        if (expression.Kind == "param")
        {
            ExpectParameter(ParameterMarker(expression.Text), type);
        }

        if (expression.ValueSources.Length != 0)
        {
            foreach (OwnerExpression source in expression.ValueSources)
            {
                RequireType(source, type, allowNumeric);
            }

            expression.Type = type;
        }
    }

    private string? CommonType(IEnumerable<OwnerExpression> expressions, bool allowNumeric = true)
    {
        var group = expressions.ToArray();
        string? type = group.Select(TypeOf).FirstOrDefault(value => value is not null);
        if (type is null)
        {
            return null;
        }

        if (group.Length > 1 && group.Any(value => TypeOf(value) == OwnerColumnTypes.Opaque))
        {
            throw TypeProblem("Return this column as it is, or test it with is null. The checker cannot compare or combine its saved type.");
        }

        if (allowNumeric && OwnerColumnTypes.IsNumeric(type))
        {
            type = WidestNumber(group);
            unsafeNumbers |= group.Length > 1 && MayOverflow(group);
        }

        foreach (OwnerExpression expression in group)
        {
            RequireType(expression, type, allowNumeric);
        }

        return type;
    }

    private string WidestNumber(OwnerExpression[] values)
    {
        string?[] types = [.. values.Where(value => value.Kind != "number").Select(TypeOf)];
        return types.Contains("Float") ? "Float"
            : types.Contains("Decimal") ? "Decimal"
            : values.Any(value => TypeOf(value) == "Float") ? "Float" : "Int";
    }

    private bool MayOverflow(OwnerExpression[] values) => values.Any(value => TypeOf(value) == "Decimal") && engine switch
    {
        DatabaseEngine.SqlServer => true,
        DatabaseEngine.Postgres => values.Any(value => value.Kind != "number" && TypeOf(value) == "Float"),
        _ => false,
    };

    private string NumericType(IEnumerable<OwnerExpression> operands)
    {
        var values = operands.ToArray();
        string type = WidestNumber(values);
        foreach (OwnerExpression operand in values)
        {
            RequireType(operand, type, allowNumeric: true);
        }

        return type;
    }

    private string TextType(IEnumerable<OwnerExpression> operands)
    {
        foreach (OwnerExpression operand in operands)
        {
            RequireType(operand, "Text");
        }

        return "Text";
    }

    private string? ExpressionType(OwnerExpression expression)
    {
        OwnerExpression[] operands = expression.Operands;
        switch (expression.Kind)
        {
            case "number":
                return expression.Text.Contains('.') ? "Float" : "Int";
            case "text":
                return "Text";
            case "column":
            case "param":
                return TypeOf(expression);
            case "cast":
                return expression.Text == "text" ? "Text" : "Int";
            case "bool":
            case "and":
            case "or":
            case "not":
            case "exists":
            case "null":
                return "Bool";
            case "compare" when expression.Text == "like":
                TextType(operands);
                return "Bool";
            case "compare":
            case "list":
            case "between":
                CommonType(operands);
                return "Bool";
            case "in":
                CommonType(expression.Query!.Branches.Select(branch => branch.Items[0].Expression).Prepend(operands[0]));
                return "Bool";
            case "select":
                return CommonType(expression.ValueSources);
            case "math" when expression.Text == "||":
                return TextType(operands);
            case "math":
            case "minus":
                return NumericType(operands);
            case "case":
                expression.ValueSources = [.. operands.Where((_, index) => index % 2 == 1 || index == operands.Length - 1)];
                return CommonType(expression.ValueSources);
            case "call":
                string function = expression.Text.Split(' ')[0];
                if (function is "min" or "max" or "coalesce" or "nullif")
                {
                    expression.ValueSources = operands;
                }

                return FunctionType(function, operands);
            default:
                return null;
        }
    }

    private string? FunctionType(string function, OwnerExpression[] operands)
    {
        switch (function)
        {
            case "count":
                return "Int";
            case "sum":
            case "abs":
                return NumericType(operands);
            case "round":
                RequireType(operands[1], "Int");
                return NumericType([operands[0]]);
            case "avg":
                return NumericType(operands) == "Decimal" ? "Decimal" : "Float";
            case "lower":
            case "upper":
            case "trim":
            case "replace":
                return TextType(operands);
            case "length":
                TextType(operands);
                return "Int";
            default:
                if (operands.Any(operand => TypeOf(operand) == OwnerColumnTypes.Opaque))
                {
                    throw TypeProblem($"Use {function} with a number, text, date or identifier column. The checker cannot judge this saved type.");
                }

                return CommonType(operands);
        }
    }

    private void RequireStored(OwnerExpression expression, string type, string column)
    {
        if (type == OwnerColumnTypes.Opaque)
        {
            if (expression.Kind is not ("param" or "nothing"))
            {
                throw TypeProblem($"Fill {column} with a value such as $1 or with null. The checker cannot judge its saved type.");
            }

            return;
        }

        bool wider = type is "Float" or "Decimal" && TypeOf(expression) is { } actual
            && (actual == "Int" || expression.Kind == "number" && actual == "Float");
        RequireType(expression, type, allowNumeric: wider);
    }

    private string WriteValue(OwnerExpression expression, OwnerSelect? branch, OwnerTable table, string column)
    {
        string sql = Emit(expression, branch);
        RequireStored(expression, ColumnType(table, column), column);
        return sql;
    }
}
