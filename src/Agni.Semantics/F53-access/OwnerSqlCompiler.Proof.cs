namespace Agni.Semantics;

internal sealed partial class OwnerSqlCompiler
{
    private static void RecordConjuncts(OwnerExpression expression, OwnerSource? onlyFor, OwnerSelect branch)
    {
        if (expression.Kind == "and")
        {
            RecordConjuncts(expression.Operands[0], onlyFor, branch);
            RecordConjuncts(expression.Operands[1], onlyFor, branch);
        }
        else
        {
            branch.Conjuncts.Add((expression, onlyFor));
        }
    }

    private static bool IsOwner(OwnerExpression expression) => expression is { Kind: "param", Text: "$owner" };

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private static bool IsColumn(OwnerExpression expression, OwnerSource source, string column) =>
        expression.Kind == "column" && ReferenceEquals(expression.From, source) && Same(expression.Column, column);

    private OwnerRule Rule(OwnerSource source) => rules[source.Table!.Name];

    private OwnedTable Root(OwnerRule rule) => rule is ThroughTable link ? Root(rules[link.Parent]) : (OwnedTable)rule;

    private bool Free(OwnerRule rule, bool change)
    {
        if (access.Public || access.SignedIn || access.Keys.Count > 0)
        {
            return false;
        }

        OwnedTable owned = Root(rule);
        IReadOnlyList<string> allowed = change ? owned.Change : owned.Read;
        return access.Roles.Count > 0 && access.Roles.All(allowed.Contains);
    }

    private bool FreeToAlter(OwnerRule rule) => Free(rule, change: true) && Free(rule, change: false);

    private static IEnumerable<OwnerExpression> EqualTo(
        IEnumerable<OwnerExpression> conditions, OwnerSource source, string column)
    {
        foreach (OwnerExpression condition in conditions)
        {
            if (condition is not { Kind: "compare", Text: "=" })
            {
                continue;
            }

            OwnerExpression left = condition.Operands[0];
            OwnerExpression right = condition.Operands[1];
            if (IsColumn(left, source, column))
            {
                yield return right;
            }

            if (IsColumn(right, source, column))
            {
                yield return left;
            }
        }
    }

    private bool Guarded(OwnerSource source, OwnerSelect branch)
    {
        OwnerExpression[] conditions = [.. branch.Conjuncts
            .Where(term => term.OnlyFor is null || ReferenceEquals(term.OnlyFor, source))
            .Select(term => term.Condition)];
        if (Rule(source) is OwnedTable owned)
        {
            return EqualTo(conditions, source, owned.Column).Any(IsOwner);
        }

        var link = (ThroughTable)Rule(source);
        return EqualTo(conditions, source, link.Column).Any(expression => Key(expression, link, branch))
            || conditions.Any(condition => ThroughCondition(condition, source, link));
    }

    private bool ThroughCondition(OwnerExpression condition, OwnerSource source, ThroughTable link)
    {
        if (condition.Kind == "in")
        {
            return IsColumn(condition.Operands[0], source, link.Column) && KeyOf(condition.Query!, link);
        }

        if (condition.Kind != "exists" || condition.Query is not { Branches: [var inner], Limit: null }
            || inner.Aggregates || inner.Group.Count != 0 || inner.Having is not null)
        {
            return false;
        }

        return EqualTo(inner.Conjuncts.Where(term => term.OnlyFor is null).Select(term => term.Condition), source, link.Column)
            .Any(expression => Key(expression, link, inner));
    }

    private bool KeyOf(OwnerQuery query, ThroughTable link, bool allowCompany = false) =>
        query.Branches.All(branch => branch.Items is [var item] && Key(item.Expression, link, branch, allowCompany));

    private bool Key(OwnerExpression expression, ThroughTable link, OwnerSelect? branch, bool allowCompany = false)
    {
        if (expression.Kind == "select")
        {
            return KeyOf(expression.Query!, link, allowCompany);
        }

        if (expression.Kind != "column" || expression.From?.Table is not { } table
            || !Same(table.Name, link.Parent) || !Same(expression.Column, link.ParentColumn))
        {
            return false;
        }

        for (OwnerSelect? scope = branch; scope is not null; scope = scope.Outer)
        {
            if (scope.From.Contains(expression.From))
            {
                return (allowCompany && company is not null) || Guarded(expression.From, scope);
            }
        }

        return false;
    }

    private void Prove(OwnerSelect branch, bool change)
    {
        foreach (OwnerSource source in branch.From)
        {
            if (source.Table is null)
            {
                continue;
            }

            OwnerRule rule = Rule(source);
            if (rule is SharedTable || (change ? FreeToAlter(rule) : Free(rule, change: false)) || Guarded(source, branch))
            {
                continue;
            }

            string message = rule is OwnedTable owned
                ? $"Guard {source.Alias} with {source.Alias}.{owned.Column} = $owner in where or the join condition."
                : $"Join {source.Alias} to its parent {((ThroughTable)rule).Parent} on the saved foreign key and guard the parent with $owner.";
            throw new OwnerSqlRefusal(message);
        }
    }
}
