using System.Collections.Frozen;
using AgniWatch;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

public sealed record StoredField(string Table, string Column);

public sealed class FieldProtection
{
    private readonly FieldKeySet keys;
    private readonly FrozenSet<string> selected;

    public FieldProtection(FieldKeySet keys, IReadOnlyList<StoredField> fields)
    {
        ArgumentNullException.ThrowIfNull(keys);
        ArgumentNullException.ThrowIfNull(fields);
        this.keys = keys;
        selected = Select(fields) ?? throw new ArgumentException("Select distinct declared text fields.", nameof(fields));
    }

    internal static FrozenSet<string>? Select(IReadOnlyList<StoredField> fields)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        int left = Frame.Most;
        foreach (StoredField field in fields)
        {
            if (field is null || !SiteCheck.IsFieldName(field.Table) || !SiteCheck.IsFieldName(field.Column))
            {
                return null;
            }

            string name = field.Table + "." + field.Column;
            if (name.Length > 160 || (left -= name.Length) < 0 || !names.Add(name))
            {
                return null;
            }
        }

        return names.Count == 0 ? null : names.ToFrozenSet(StringComparer.OrdinalIgnoreCase);
    }

    internal bool Fits(ApprovedActions approved) => Fits(selected, approved.Actions);

    internal static bool Fits(FrozenSet<string> names, IEnumerable<RowAction> actions)
    {
        HashSet<string> matched = new(StringComparer.Ordinal);
        bool Uses(string table, string column) => names.Contains(table + "." + column);
        bool Linked(Relation via) => Uses(via.Table, via.Person) || Uses(via.Table, via.Target);

        foreach (RowAction action in actions)
        {
            Resource resource = action.Resource;
            string table = resource.Table;
            if (Uses(table, resource.Key)
                || resource.Ownership is OwnedBy owner && Uses(table, owner.Field)
                || action.RequireAll.Any(rule => Uses(table, rule.Field) || rule is MemberOf member && Linked(member.Via))
                || action.Allow is Identified actor && actor.AnyOf.OfType<Related>().Any(link => Linked(link.Via))
                || action.Effect is Sum sum && Uses(table, sum.Source.Name))
            {
                return false;
            }

            if (action.Effect.IsTotal)
            {
                continue;
            }

            var (_, writes, gives) = action.Effect.Fields();
            foreach (Field field in writes.Concat(gives))
            {
                string name = table + "." + field.Name;
                if (names.TryGetValue(name, out string? canonical))
                {
                    if (field.Kind != Field.TextKind || name != canonical)
                    {
                        return false;
                    }

                    matched.Add(name);
                }
            }
        }

        return matched.Count == names.Count;
    }

    internal Operation Begin() => new(selected, keys.Acquire());

    internal sealed class Operation(FrozenSet<string> names, FieldKeySet.Lease lease) : IDisposable
    {
        internal IReadOnlyList<object> Prepare(CheckedOperation operation, IReadOnlyList<object> values)
        {
            object[]? changed = null;
            for (int i = 0; i < operation.Slots.Length; i++)
            {
                if (operation.Slots[i].Input is not { Kind: Field.TextKind } field)
                {
                    continue;
                }

                string name = operation.Table + "." + field.Name;
                if (names.Contains(name))
                {
                    changed ??= [.. values];
                    changed[i] = lease.Seal(name, values[i] as string ?? throw new InvalidDataException("Expected text."));
                }
            }

            return changed ?? values;
        }

        internal bool Includes(string table, Field field) => names.Contains(table + "." + field.Name);

        internal string Open(string table, Field field, string text) => lease.Open(table + "." + field.Name, text);

        public void Dispose() => lease.Dispose();
    }
}
