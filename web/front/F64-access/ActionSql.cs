using System.Globalization;
using System.Text.Json;

namespace AgniWeb.Front;

internal enum RowProvider { Sqlite, Postgres, SqlServer }

internal sealed class ActionSql
{
    private readonly RowProvider provider;
    private readonly List<object> values = [];
    private readonly RowOperation bound;
    private readonly Resource resource;
    private bool Server => provider == RowProvider.SqlServer;

    private ActionSql(RowOperation operation, RowProvider provider)
    {
        bound = operation;
        this.provider = provider;
        resource = operation.Action.Resource;
    }

    internal string Text { get; private set; } = "";
    internal IReadOnlyList<object> Values => values;
    internal bool Changes => bound.Action.Effect is not (ReadOne or ReadMany);
    internal long? Actor => bound.Actor;
    internal long Limit => bound.Limit;
    internal string Name => bound.Action.Name;

    internal static ActionSql? Prepare(RowOperation operation, RowProvider provider)
    {
        if (!Enum.IsDefined(provider) || operation.Action.Resource.Table.Equals("agni_changes", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        ActionSql command = new(operation, provider);
        if (command.Build() is not { } text)
        {
            return null;
        }

        command.Text = text;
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

    private string Parameter(object value)
    {
        values.Add(value);
        return "$" + values.Count.ToString(CultureInfo.InvariantCulture);
    }

    private static object Value(JsonElement field) => field.ValueKind switch
    {
        JsonValueKind.Number => field.GetInt64(),
        JsonValueKind.String => field.GetString()!,
        JsonValueKind.True or JsonValueKind.False => field.GetBoolean(),
        _ => throw new InvalidDataException("A command value is outside its declared type."),
    };

    private string BuildLink(Relation via, string target) =>
        $"exists (select 1 from {Column(via.Table)} as m where m.{Column(via.Person)} = {Parameter(bound.Actor!.Value)} and m.{Column(via.Target)} = r.{Column(target)})";

    private string Filter()
    {
        List<string> all = [];
        if (bound.Key.ValueKind != JsonValueKind.Undefined)
        {
            all.Add($"r.{Column(resource.Key)} = {Parameter(Value(bound.Key))}");
        }

        foreach (Condition condition in bound.Action.RequireAll)
        {
            all.Add(condition switch
            {
                IsTrue yes => $"r.{Column(yes.Field)} = {(provider == RowProvider.Postgres ? "true" : "1")}",
                MemberOf link => BuildLink(link.Via, link.Field),
                _ => throw new InvalidDataException("Unknown required condition."),
            });
        }

        if (bound.Action.Allow is Identified identified)
        {
            List<string> reasons = [];
            foreach (Reason reason in identified.AnyOf)
            {
                reasons.Add(reason switch
                {
                    Owner when resource.Ownership is OwnedBy owner => $"r.{Column(owner.Field)} = {Parameter(bound.Actor!.Value)}",
                    Related related => BuildLink(related.Via, resource.Key),
                    Role => Parameter(bound.HasRole ? 1L : 0L) + " = 1",
                    _ => throw new InvalidDataException("Unknown reason for access."),
                });
            }

            all.Add("(" + string.Join(" or ", reasons) + ")");
        }

        return all.Count == 0 ? "" : " where " + string.Join(" and ", all);
    }

    private string? Build()
    {
        string table = Column(resource.Table);
        string fields = string.Join(", ", bound.Output.Select(f => Column(f.Name)));
        if (!Changes)
        {
            if (fields.Length == 0 || bound.Limit <= 0)
            {
                return null;
            }

            string top = Server ? "top (" + Parameter(bound.Limit) + ") " : "";
            string where = Filter();
            string limit = Server ? "" : " limit " + Parameter(bound.Limit);
            return $"select {top}{fields} from {table} as r{where} order by r.{Column(resource.Key)}{limit}";
        }

        if (bound.Action.Effect is RemoveOne)
        {
            return (Server ? $"delete r from {table} as r" : $"delete from {table} as r") + Filter();
        }

        string output = Server && fields.Length != 0
            ? " output " + string.Join(", ", bound.Output.Select(f => "inserted." + Column(f.Name))) : "";
        string returning = !Server && fields.Length != 0 ? " returning " + fields : "";
        string[] names = [.. bound.Writes.Keys.Order(StringComparer.Ordinal)];
        if (bound.Action.Effect is ChangeOne)
        {
            string assignments = string.Join(", ", names.Select(name => Column(name) + " = " + Parameter(Value(bound.Writes[name]))));
            string start = Server ? $"update r set {assignments}{output} from {table} as r" : $"update {table} as r set {assignments}";
            return start + Filter() + returning;
        }

        if (bound.Action.Effect is not Create || bound.Action.RequireAll.Length != 0
            || bound.Action.Allow is Identified caller && !bound.HasRole && !caller.AnyOf.Any(static reason => reason is Owner))
        {
            return null;
        }

        List<string> columns = [.. names.Select(Column)];
        List<string> markers = [.. names.Select(name => Parameter(Value(bound.Writes[name])))];
        if (resource.Ownership is OwnedBy owned)
        {
            if (bound.Actor is not { } actor)
            {
                return null;
            }

            columns.Add(Column(owned.Field));
            markers.Add(Parameter(actor));
        }

        return columns.Count == 0 ? null :
            $"insert into {table} ({string.Join(", ", columns)}){output} values ({string.Join(", ", markers)}){returning}";
    }
}
