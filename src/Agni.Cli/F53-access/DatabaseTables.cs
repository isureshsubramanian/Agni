using System.Data.Common;
using System.Globalization;
using Agni.Semantics;

namespace Agni.Cli;

internal static class DatabaseTables
{
    private const string PostgresKinds = "('r', 'p', 'v', 'm', 'f')";

    public static async Task<OwnerDatabaseStructure> ReadAsync(DbConnection connection, string engine, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return Clear(engine switch
        {
            "postgresql" => await ReadPostgresAsync(connection, stop).ConfigureAwait(false),
            "sqlserver" => await ReadSqlServerAsync(connection, stop).ConfigureAwait(false),
            _ => await ReadSqliteAsync(connection, stop).ConfigureAwait(false),
        });
    }

    public static async Task<IReadOnlySet<string>> ReachingFrameworkAsync(DbConnection connection, DatabaseEngine engine, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(connection);
        List<object?[]> rows = await RowsAsync(connection, engine switch
        {
            DatabaseEngine.Postgres => "select n.nspname::text, c.relname::text, 0, case when pg_table_is_visible(c.oid) then 1 else 0 end, pg_get_viewdef(c.oid) "
                + "from pg_class c join pg_namespace n on n.oid = c.relnamespace where c.relkind in ('v', 'm') and n.nspname not in ('pg_catalog', 'information_schema') "
                + $"union all select n.nspname::text, p.proname::text, 1, case when pg_function_is_visible(p.oid) then 1 else 0 end, {PostgresBody(connection)} "
                + "from pg_proc p join pg_namespace n on n.oid = p.pronamespace where n.nspname not in ('pg_catalog', 'information_schema')",
            DatabaseEngine.SqlServer => "select schema_name(o.schema_id), o.name, case when o.type = 'V' then 0 else 1 end, case when schema_name(o.schema_id) in ('dbo', schema_name()) then 1 else 0 end, m.definition "
                + "from sys.objects o join sys.sql_modules m on m.object_id = o.object_id where o.type in ('V', 'IF', 'TF', 'FN') "
                + "union all select schema_name(s.schema_id), s.name, k.called, case when schema_name(s.schema_id) in ('dbo', schema_name()) then 1 else 0 end, s.base_object_name + case when k.called = 1 then '(' else '' end "
                + "from sys.synonyms s cross join (values (0), (1)) k(called)",
            _ => "select 'main', name, 0, 1, sql from sqlite_schema where type = 'view' or sql like 'create virtual %'",
        }, null, stop).ConfigureAwait(false);
        return SqlCommands.ReachingFramework(
            [.. rows.Select(static row => new DatabaseDefinition(Text(row[0]), Text(row[1]), Number(row[2]) == 1, Number(row[3]) == 1, row[4] is null ? null : Text(row[4])))], engine);
    }

    private static string PostgresBody(DbConnection connection) =>
        int.TryParse(connection.ServerVersion.Split('.')[0], NumberStyles.None, CultureInfo.InvariantCulture, out int version) && version < 14
            ? "p.prosrc"
            : "coalesce(pg_get_function_sqlbody(p.oid), p.prosrc)";

    private static OwnerDatabaseStructure Clear(OwnerDatabaseStructure read)
    {
        HashSet<string> twice = [.. read.Tables.GroupBy(static table => table.Name, StringComparer.OrdinalIgnoreCase)
            .Where(static same => same.Count() > 1).Select(static same => same.Key)];
        return read with
        {
            Tables = [.. read.Tables.Where(table => !twice.Contains(table.Name, StringComparer.OrdinalIgnoreCase)
                && table.Fields.DistinctBy(static field => field.Name, StringComparer.OrdinalIgnoreCase).Count() == table.Fields.Count)],
        };
    }

    private static async Task<OwnerDatabaseStructure> ReadSqliteAsync(DbConnection connection, CancellationToken stop)
    {
        List<(string Name, bool View)> names = [];
        foreach (object?[] row in await RowsAsync(connection, "select name, type from sqlite_schema where type in ('table', 'view') and name not like 'sqlite!_%' escape '!' order by name", null, stop).ConfigureAwait(false))
        {
            names.Add((Text(row[0]), Text(row[1]) == "view"));
        }

        List<OwnerTable> tables = [];
        List<OwnerForeignKey> keys = [];
        var primaryKeys = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach ((string name, bool view) in names)
        {
            List<DescribedColumn> columns = [];
            List<(long Place, string Name)> primary = [];
            foreach (object?[] row in await RowsAsync(connection, "select name, type, \"notnull\", pk from pragma_table_xinfo(@p1) where hidden <> 1 order by cid", name, stop).ConfigureAwait(false))
            {
                bool key = Number(row[3]) > 0;
                columns.Add(new DescribedColumn(Text(row[0]), Text(row[1]), Number(row[2]) == 0 && !key));
                if (key)
                {
                    primary.Add((Number(row[3]), Text(row[0])));
                }
            }

            tables.Add(new OwnerTable(name, columns, view));
            primaryKeys[name] = [.. primary.OrderBy(static part => part.Place).Select(static part => part.Name)];
            var links = new SortedDictionary<long, List<(string Parent, string From, string? To)>>();
            foreach (object?[] row in await RowsAsync(connection, "select id, \"table\", \"from\", \"to\" from pragma_foreign_key_list(@p1) order by id, seq", name, stop).ConfigureAwait(false))
            {
                long id = Number(row[0]);
                if (!links.TryGetValue(id, out var parts))
                {
                    links[id] = parts = [];
                }

                parts.Add((Text(row[1]), Text(row[2]), row[3] is string to ? to : null));
            }

            foreach (List<(string Parent, string From, string? To)> parts in links.Values)
            {
                keys.Add(new OwnerForeignKey(name, [.. parts.Select(static part => part.From)], parts[0].Parent,
                    [.. parts.Select(static part => part.To ?? string.Empty)]));
            }
        }

        return new OwnerDatabaseStructure(tables, [.. keys.Select(key => key.ParentColumns.Any(string.IsNullOrEmpty) ? WithPrimaryKey(key, primaryKeys) : key)]);
    }

    private static OwnerForeignKey WithPrimaryKey(OwnerForeignKey key, Dictionary<string, List<string>> primaryKeys) =>
        primaryKeys.TryGetValue(key.Parent, out List<string>? primary) && primary.Count == key.Columns.Count
            ? key with { ParentColumns = [.. primary] }
            : key with { ParentColumns = [.. key.Columns.Select(static _ => "?")] };

    private static async Task<OwnerDatabaseStructure> ReadPostgresAsync(DbConnection connection, CancellationToken stop)
    {
        var columns = new SortedDictionary<string, (bool View, List<DescribedColumn> Fields)>(StringComparer.Ordinal);
        foreach (object?[] row in await RowsAsync(connection,
            "select c.relname, c.relkind::text, a.attname, format_type(a.atttypid, a.atttypmod), a.attnotnull, "
            + "exists (select 1 from pg_inherits i where i.inhrelid = c.oid) from pg_class c "
            + "join pg_namespace n on n.oid = c.relnamespace left join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped "
            + $"where n.nspname = current_schema() and c.relkind in {PostgresKinds} order by c.relname, a.attnum", null, stop).ConfigureAwait(false))
        {
            string table = Text(row[0]);
            if (!columns.TryGetValue(table, out var entry))
            {
                columns[table] = entry = (Text(row[1]) is not ("r" or "p") || row[5] is true, []);
            }

            if (row[2] is string column)
            {
                entry.Fields.Add(new DescribedColumn(column, Text(row[3]), row[4] is not true));
            }
        }

        List<OwnerForeignKey> keys = await KeysAsync(connection,
            "select con.oid::bigint, c.relname, p.relname, ca.attname, pa.attname from pg_constraint con "
            + "join pg_class c on c.oid = con.conrelid join pg_namespace n on n.oid = c.relnamespace "
            + "join pg_class p on p.oid = con.confrelid join pg_namespace pn on pn.oid = p.relnamespace "
            + "cross join lateral unnest(con.conkey, con.confkey) with ordinality as k(child, parent, place) "
            + "join pg_attribute ca on ca.attrelid = con.conrelid and ca.attnum = k.child "
            + "join pg_attribute pa on pa.attrelid = con.confrelid and pa.attnum = k.parent "
            + "where con.contype = 'f' and con.conparentid = 0 and coalesce(to_jsonb(con) ->> 'conenforced', 'true') = 'true' and n.nspname = current_schema() and pn.nspname = current_schema() order by con.oid, k.place", stop).ConfigureAwait(false);
        return new OwnerDatabaseStructure([.. columns.Select(static pair => new OwnerTable(pair.Key, pair.Value.Fields, pair.Value.View))], keys);
    }

    private static async Task<OwnerDatabaseStructure> ReadSqlServerAsync(DbConnection connection, CancellationToken stop)
    {
        var columns = new SortedDictionary<string, (bool View, List<DescribedColumn> Fields)>(StringComparer.Ordinal);
        foreach (object?[] row in await RowsAsync(connection,
            "select o.name, o.type, c.name, type_name(c.system_type_id), c.max_length, c.precision, c.scale, c.is_nullable from sys.objects o "
            + "left join sys.columns c on c.object_id = o.object_id where o.schema_id = schema_id() and o.type in ('U', 'V') order by o.name, c.column_id", null, stop).ConfigureAwait(false))
        {
            string table = Text(row[0]);
            if (!columns.TryGetValue(table, out var entry))
            {
                columns[table] = entry = (Text(row[1]).Trim() == "V", []);
            }

            if (row[2] is string column)
            {
                entry.Fields.Add(new DescribedColumn(column, ServerType(Text(row[3]), Number(row[4]), Number(row[5]), Number(row[6])), row[7] is true));
            }
        }

        List<OwnerForeignKey> keys = await KeysAsync(connection,
            "select fk.object_id, po.name, ro.name, pc.name, rc.name from sys.foreign_keys fk "
            + "join sys.foreign_key_columns fkc on fkc.constraint_object_id = fk.object_id "
            + "join sys.objects po on po.object_id = fk.parent_object_id join sys.objects ro on ro.object_id = fk.referenced_object_id "
            + "join sys.columns pc on pc.object_id = fkc.parent_object_id and pc.column_id = fkc.parent_column_id "
            + "join sys.columns rc on rc.object_id = fkc.referenced_object_id and rc.column_id = fkc.referenced_column_id "
            + "where fk.is_disabled = 0 and po.schema_id = schema_id() and ro.schema_id = schema_id() order by fk.object_id, fkc.constraint_column_id", stop).ConfigureAwait(false);
        return new OwnerDatabaseStructure([.. columns.Select(static pair => new OwnerTable(pair.Key, pair.Value.Fields, pair.Value.View))], keys);
    }

    private static string ServerType(string name, long length, long precision, long scale) => name switch
    {
        "nvarchar" or "nchar" => $"{name}({(length < 0 ? "max" : (length / 2).ToString(CultureInfo.InvariantCulture))})",
        "varchar" or "char" or "varbinary" or "binary" => $"{name}({(length < 0 ? "max" : length.ToString(CultureInfo.InvariantCulture))})",
        "decimal" or "numeric" => string.Create(CultureInfo.InvariantCulture, $"{name}({precision},{scale})"),
        "datetime2" or "datetimeoffset" or "time" => string.Create(CultureInfo.InvariantCulture, $"{name}({scale})"),
        _ => name,
    };

    private static async Task<List<OwnerForeignKey>> KeysAsync(DbConnection connection, string sql, CancellationToken stop)
    {
        var links = new List<(long Id, string Table, string Parent, List<string> From, List<string> To)>();
        foreach (object?[] row in await RowsAsync(connection, sql, null, stop).ConfigureAwait(false))
        {
            long id = Number(row[0]);
            if (links.Count == 0 || links[^1].Id != id)
            {
                links.Add((id, Text(row[1]), Text(row[2]), [], []));
            }

            links[^1].From.Add(Text(row[3]));
            links[^1].To.Add(Text(row[4]));
        }

        return [.. links.Select(static link => new OwnerForeignKey(link.Table, link.From, link.Parent, link.To))];
    }

    private static async Task<List<object?[]>> RowsAsync(DbConnection connection, string sql, string? value, CancellationToken stop)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = sql;
        if (value is not null)
        {
            DbParameter parameter = command.CreateParameter();
            parameter.ParameterName = "@p1";
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }

        List<object?[]> rows = [];
        await using DbDataReader reader = await command.ExecuteReaderAsync(stop).ConfigureAwait(false);
        while (await reader.ReadAsync(stop).ConfigureAwait(false))
        {
            object?[] row = new object?[reader.FieldCount];
            for (int i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string Text(object? value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;

    private static long Number(object? value) => value is null ? 0 : Convert.ToInt64(value, CultureInfo.InvariantCulture);
}
