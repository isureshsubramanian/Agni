namespace Agni.Semantics;

internal sealed record Pat(string? Key, IReadOnlyList<Pat> Args)
{
    public static Pat Wild { get; } = new(null, []);

    public bool IsWild => Key is null;

    public static Pat Of(string key) => new(key, []);
}

internal sealed class Coverage
{
    public const int StepBudget = 200_000;

    private readonly Dictionary<string, List<Pat[]>> _memo = new(StringComparer.Ordinal);
    private int _steps;

    public bool OverBudget { get; private set; }

    public List<Pat[]> Missing(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, int limit)
    {
        var found = new List<Pat[]>();
        if (!OverBudget)
        {
            Search(types, rows, query, limit, found);
        }

        return found;
    }

    public static string Describe(AgniType type, Pat pattern)
    {
        if (pattern.IsWild)
        {
            return "_";
        }

        if (type.Data?.FindCase(pattern.Key!) is { } made)
        {
            if (made.Fields.Count == 0)
            {
                return BuiltInTypes.IsOkWithoutValue(made) ? made.Name + "()" : made.Name;
            }

            var parts = new List<string>();
            for (int i = 0; i < made.Fields.Count; i++)
            {
                parts.Add(i < pattern.Args.Count ? Describe(made.Fields[i].Type, pattern.Args[i]) : "_");
            }

            return made.Name + "(" + string.Join(", ", parts) + ")";
        }

        return pattern.Key!;
    }

    private static IReadOnlyList<string>? Constructors(AgniType type)
    {
        if (type.Data is { } data)
        {
            return [.. data.Cases.Select(c => c.Name)];
        }

        return type == AgniType.Bool ? ["false", "true"] : null;
    }

    private static IReadOnlyList<AgniType> FieldTypes(AgniType type, string key) =>
        type.Data?.FindCase(key) is { } made ? [.. made.Fields.Select(f => f.Type)] : [];

    private void Search(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, int limit, List<Pat[]> found)
    {
        if (found.Count >= limit || OverBudget)
        {
            return;
        }

        if (rows.Any(r => Array.TrueForAll(r, p => p.IsWild)))
        {
            return;
        }

        if (++_steps > StepBudget)
        {
            OverBudget = true;
            return;
        }

        string key = Key(types, rows, query, limit - found.Count);
        if (!_memo.TryGetValue(key, out List<Pat[]>? known))
        {
            known = [];
            SearchUncached(types, rows, query, limit - found.Count, known);
            _memo[key] = known;
        }

        foreach (Pat[] witness in known)
        {
            if (found.Count >= limit)
            {
                return;
            }

            found.Add(witness);
        }
    }

    private static string Key(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, int limit)
    {
        var text = new System.Text.StringBuilder();
        text.Append(limit).Append('|');
        foreach (AgniType type in types)
        {
            text.Append(type).Append(';');
        }

        text.Append('|');
        Write(text, query);
        foreach (Pat[] row in rows)
        {
            text.Append('/');
            Write(text, row);
        }

        return text.ToString();
    }

    private static void Write(System.Text.StringBuilder text, IReadOnlyList<Pat> patterns)
    {
        foreach (Pat pattern in patterns)
        {
            if (pattern.IsWild)
            {
                text.Append('_');
            }
            else
            {
                text.Append(pattern.Key!.Length).Append(':').Append(pattern.Key).Append('(');
                Write(text, pattern.Args);
                text.Append(')');
            }

            text.Append(',');
        }
    }

    private void SearchUncached(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, int limit, List<Pat[]> found)
    {

        if (types.Count == 0)
        {
            if (rows.Count == 0)
            {
                found.Add([]);
            }

            return;
        }

        AgniType first = types[0];
        Pat head = query[0];
        if (!head.IsWild)
        {
            Specialize(types, rows, query, head.Key!, limit, found);
            return;
        }

        IReadOnlyList<string>? constructors = Constructors(first);
        var heads = new HashSet<string>(rows.Where(r => !r[0].IsWild).Select(r => r[0].Key!), StringComparer.Ordinal);
        if (constructors is null || constructors.Count == 0)
        {
            foreach (Pat[] tail in DefaultWitnesses(types, rows, query, limit - found.Count))
            {
                found.Add([Pat.Wild, .. tail]);
            }

            return;
        }

        List<Pat[]>? rest = null;
        foreach (string key in constructors)
        {
            if (found.Count >= limit)
            {
                return;
            }

            if (heads.Contains(key))
            {
                Specialize(types, rows, query, key, limit, found);
                continue;
            }

            rest ??= DefaultWitnesses(types, rows, query, limit);
            var missing = new Pat(key, [.. FieldTypes(first, key).Select(_ => Pat.Wild)]);
            foreach (Pat[] tail in rest)
            {
                if (found.Count >= limit)
                {
                    return;
                }

                found.Add([missing, .. tail]);
            }
        }
    }

    private List<Pat[]> DefaultWitnesses(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, int limit)
    {
        Pat[][] defaults = [.. rows.Where(r => r[0].IsWild).Select(r => r[1..])];
        var rest = new List<Pat[]>();
        Search([.. types.Skip(1)], defaults, query[1..], limit, rest);
        return rest;
    }

    private void Specialize(IReadOnlyList<AgniType> types, IReadOnlyList<Pat[]> rows, Pat[] query, string key, int limit, List<Pat[]> found)
    {
        IReadOnlyList<AgniType> fields = FieldTypes(types[0], key);
        int arity = fields.Count;
        var specialized = new List<Pat[]>();
        foreach (Pat[] row in rows)
        {
            Pat head = row[0];
            if (head.IsWild)
            {
                specialized.Add([.. Enumerable.Repeat(Pat.Wild, arity), .. row[1..]]);
            }
            else if (string.Equals(head.Key, key, StringComparison.Ordinal))
            {
                specialized.Add([.. Padded(head.Args, arity), .. row[1..]]);
            }
        }

        Pat[] subQuery = query[0].IsWild
            ? [.. Enumerable.Repeat(Pat.Wild, arity), .. query[1..]]
            : [.. Padded(query[0].Args, arity), .. query[1..]];
        var inner = new List<Pat[]>();
        Search([.. fields, .. types.Skip(1)], specialized, subQuery, limit - found.Count, inner);
        foreach (Pat[] witness in inner)
        {
            found.Add([new Pat(key, witness[..arity]), .. witness[arity..]]);
        }
    }

    private static IEnumerable<Pat> Padded(IReadOnlyList<Pat> args, int arity) =>
        Enumerable.Range(0, arity).Select(i => i < args.Count ? args[i] : Pat.Wild);
}
