using System.Globalization;
using System.Text.Json;

namespace AgniWeb.Front;

internal enum RowProvider { Sqlite, Postgres, SqlServer }

internal enum ArgumentKind { Input, Actor, Limit, Role, Least, Most }

internal sealed record CommandArgument(ArgumentKind Kind, Field? Field);

internal sealed class ActionSql
{
    private readonly RowProvider provider;
    private readonly List<CommandArgument> arguments = [];
    private readonly RowAction action;
    private readonly Resource resource;
    private bool Server => provider == RowProvider.SqlServer;

    private ActionSql(RowAction action, RowProvider provider)
    {
        this.action = action;
        this.provider = provider;
        resource = action.Resource;
    }

    internal string Text { get; private set; } = "";
    internal IReadOnlyList<CommandArgument> Arguments => arguments;
    internal IReadOnlyList<object> Values { get; private set; } = [];
    internal bool Changes => !action.Effect.IsRead;
    internal string? GuestProof { get; private set; }
    internal long? Actor { get; private set; }
    internal long Limit { get; private set; }
    internal string Name => action.Name;

    internal static ActionSql? Describe(RowAction action, RowProvider provider)
    {
        if (!Enum.IsDefined(provider) || action.Resource.Table.Equals("agni_changes", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        ActionSql command = new(action, provider);
        if (command.Build() is not { } text)
        {
            return null;
        }

        command.Text = text;
        return command;
    }

    internal static ActionSql? Prepare(RowOperation operation, RowProvider provider)
    {
        RowAction action = operation.Action;
        if (action.Effect is Create && action.Allow is Identified caller && !operation.HasRole
            && !caller.AnyOf.Any(static reason => reason is Owner))
        {
            return null;
        }

        ActionSql? command = Describe(action, provider);
        if (command is null || !command.Changes && operation.Limit <= 0
            || operation.Actor is null && command.arguments.Any(static slot => slot.Kind is ArgumentKind.Actor or ArgumentKind.Role))
        {
            return null;
        }

        command.Actor = operation.Actor;
        command.GuestProof = operation.GuestProof;
        command.Limit = operation.Limit;
        command.Values = [.. command.arguments.Select(slot => slot.Kind switch
        {
            ArgumentKind.Actor => operation.Actor!.Value,
            ArgumentKind.Role => operation.HasRole ? 1L : 0L,
            ArgumentKind.Limit => operation.Limit,
            ArgumentKind.Least => slot.Field!.Least,
            ArgumentKind.Most => slot.Field!.Most,
            ArgumentKind.Input when slot.Field!.Name == action.Resource.Key => Value(operation.Key),
            ArgumentKind.Input => Value(operation.Writes[slot.Field!.Name]),
            _ => throw new InvalidDataException("Unknown command argument."),
        })];
        return command;
    }

    private string Column(string name)
    {
        if (!SiteCheck.IsFieldName(name))
        {
            throw new InvalidDataException("An identifier is outside the declared field format.");
        }

        return Server ? $"[{name}]" : $"\"{name}\"";
    }

    private string Parameter(ArgumentKind kind, Field? field = null)
    {
        arguments.Add(new CommandArgument(kind, field));
        return "$" + arguments.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static object Value(JsonElement field) => field.ValueKind switch
    {
        JsonValueKind.Number => field.GetInt64(),
        JsonValueKind.String => field.GetString()!,
        JsonValueKind.True or JsonValueKind.False => field.GetBoolean(),
        _ => throw new InvalidDataException("A command value is outside its declared type."),
    };

    private string BuildLink(Relation via, string target, string? actor = null) =>
        $"exists (select 1 from {Column(via.Table)} as m where m.{Column(via.Person)} = {actor ?? Parameter(ArgumentKind.Actor)} and m.{Column(via.Target)} = {target})";

    private string Required(Condition condition, string value, string? actor = null) => condition switch
    {
        IsTrue => $"{value} = {(provider == RowProvider.Postgres ? "true" : "1")}",
        MemberOf link => BuildLink(link.Via, value, actor),
        _ => throw new InvalidDataException("Unknown required condition."),
    };

    private string Filter()
    {
        List<string> all = [];
        if (action.Effect.Fields().Key is { } key)
        {
            all.Add($"r.{Column(resource.Key)} = {Parameter(ArgumentKind.Input, key)}");
        }

        foreach (Condition condition in action.RequireAll)
        {
            all.Add(Required(condition, $"r.{Column(condition.Field)}"));
        }

        if (action.Allow is Identified identified)
        {
            List<string> reasons = [];
            foreach (Reason reason in identified.AnyOf)
            {
                reasons.Add(reason switch
                {
                    Owner when resource.Ownership is OwnedBy owner => $"r.{Column(owner.Field)} = {Parameter(ArgumentKind.Actor)}",
                    Related related => BuildLink(related.Via, $"r.{Column(resource.Key)}"),
                    Role => Parameter(ArgumentKind.Role) + " = 1",
                    _ => throw new InvalidDataException("Unknown reason for access."),
                });
            }

            all.Add("(" + string.Join(" or ", reasons) + ")");
        }

        return all.Count == 0 ? "" : " where " + string.Join(" and ", all);
    }

    private string Total(string table, string result)
    {
        string count = Server ? "count_big(*)" : "count(*)";
        string total = count;
        if (action.Effect is Sum sum)
        {
            string value = "r." + Column(sum.Source.Name);
            string integer = provider switch
            {
                RowProvider.Sqlite => $"typeof({value}) = 'integer'",
                RowProvider.Postgres => $"pg_catalog.pg_typeof({value}) in ('smallint', 'integer', 'bigint')",
                RowProvider.SqlServer => $"cast(sql_variant_property(cast({value} as sql_variant), 'BaseType') as nvarchar(128)) in ('tinyint', 'smallint', 'int', 'bigint')",
                _ => throw new InvalidDataException("Unsupported database."),
            };
            string least = Parameter(ArgumentKind.Least, sum.Source);
            string most = Parameter(ArgumentKind.Most, sum.Source);
            string valid = $"min(case when {integer} and {value} between {least} and {most} then 1 else 0 end) = 1";
            string addition = provider switch
            {
                RowProvider.Postgres => $"cast(sum({value}) as bigint)",
                RowProvider.SqlServer => $"sum(cast({value} as bigint))",
                _ => $"sum({value})",
            };
            total = $"case when {count} = 0 then 0 when {valid} then {addition} end";
        }

        return $"select {total} as {result} from {table} as r{Filter()}";
    }

    private string? Build()
    {
        string table = Column(resource.Table);
        var (_, writable, gives) = action.Effect.Fields();
        string fields = string.Join(", ", gives.Select(f => Column(f.Name)));
        if (action.Effect.IsTotal)
        {
            return Total(table, fields);
        }

        if (!Changes)
        {
            if (fields.Length == 0)
            {
                return null;
            }

            string top = Server ? "top (" + Parameter(ArgumentKind.Limit) + ") " : "";
            string where = Filter();
            string limit = Server ? "" : " limit " + Parameter(ArgumentKind.Limit);
            return $"select {top}{fields} from {table} as r{where} order by r.{Column(resource.Key)}{limit}";
        }

        if (action.Effect is RemoveOne)
        {
            return (Server ? $"delete r from {table} as r" : $"delete from {table} as r") + Filter();
        }

        string output = Server && fields.Length != 0
            ? " output " + string.Join(", ", gives.Select(f => "inserted." + Column(f.Name))) : "";
        string returning = !Server && fields.Length != 0 ? " returning " + fields : "";
        Field[] writes = [.. writable.OrderBy(static field => field.Name, StringComparer.Ordinal)];
        if (action.Effect is ChangeOne)
        {
            string assignments = string.Join(", ", writes.Select(field => Column(field.Name) + " = " + Parameter(ArgumentKind.Input, field)));
            string start = Server ? $"update r set {assignments}{output} from {table} as r" : $"update {table} as r set {assignments}";
            return start + Filter() + returning;
        }

        if (action.Effect is not Create || !DeclarationCheck.CanCheckCreation(action, writes))
        {
            return null;
        }

        List<string> columns = [.. writes.Select(field => Column(field.Name))];
        List<string> markers = [.. writes.Select(field => Parameter(ArgumentKind.Input, field))];
        if (resource.Ownership is OwnedBy owned)
        {
            columns.Add(Column(owned.Field));
            markers.Add(Parameter(ArgumentKind.Actor));
        }

        if (columns.Count == 0)
        {
            return null;
        }

        string insert = $"insert into {table} ({string.Join(", ", columns)}){output}";
        if (action.RequireAll.Length == 0)
        {
            return $"{insert} values ({string.Join(", ", markers)}){returning}";
        }

        string from = "";
        if (Server)
        {
            string row = string.Join(", ", columns.Select((column, i) =>
                $"cast({markers[i]} as {ServerType(i < writes.Length ? writes[i].Kind : Field.NumberKind)}) as {column}"));
            from = $" from (select {row}) as r";
            markers = [.. columns.Select(static column => "r." + column)];
        }

        Dictionary<string, string> proposed = new(StringComparer.Ordinal);
        for (int i = 0; i < columns.Count; i++)
        {
            proposed.Add(columns[i], markers[i]);
        }

        string? actor = resource.Ownership is OwnedBy ? markers[^1] : null;
        string required = string.Join(" and ", action.RequireAll.Select(condition => Required(condition, proposed[Column(condition.Field)], actor)));
        return $"{insert} select {string.Join(", ", markers)}{from} where {required}{returning}";
    }

    private static string ServerType(string kind) => kind switch
    {
        Field.TextKind => "nvarchar(max)",
        Field.NumberKind => "bigint",
        Field.YesNoKind => "bit",
        _ => throw new InvalidDataException("Unsupported proposed field type."),
    };
}
