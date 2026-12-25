namespace Agni.Semantics;

internal static class OwnerColumnTypes
{
    internal const string Opaque = "Other";

    internal static bool IsNumeric(string? type) => type is "Int" or "Float" or "Decimal";

    internal static string Read(DatabaseEngine engine, string saved)
    {
        if (saved.Contains('[', StringComparison.Ordinal))
        {
            return Opaque;
        }

        string? held = DatabaseFit.Holds(engine, saved, writing: false);
        return string.IsNullOrEmpty(held) ? ReadOther(engine, WithoutSize(saved)) : held;
    }

    private static string WithoutSize(string saved)
    {
        int open = saved.IndexOf('(', StringComparison.Ordinal);
        int close = saved.IndexOf(')', StringComparison.Ordinal);
        string name = open >= 0 && close > open ? saved[..open].TrimEnd() + saved[(close + 1)..] : saved;
        return name.Trim().ToLowerInvariant();
    }

    private static string ReadOther(DatabaseEngine engine, string name) => (engine, name) switch
    {
        (_, "date") => "Date",
        (_, "decimal" or "numeric") => "Decimal",
        (DatabaseEngine.SqlServer, "money" or "smallmoney") => "Decimal",
        (DatabaseEngine.SqlServer, "datetime" or "datetime2" or "smalldatetime") => "DateTime",
        (DatabaseEngine.SqlServer, "datetimeoffset") => "Moment",
        (DatabaseEngine.SqlServer, "uniqueidentifier") => "Uuid",
        (DatabaseEngine.SqlServer, "char" or "nchar") => "Text",
        (DatabaseEngine.SqlServer, "time") => "Time",
        (DatabaseEngine.SqlServer, _) => Opaque,
        (DatabaseEngine.Sqlite, "datetime") => "DateTime",
        (_, "timestamp" or "timestamp without time zone") => "DateTime",
        (_, "timestamptz" or "timestamp with time zone") => "Moment",
        (_, "uuid") => "Uuid",
        (_, "time" or "time without time zone") => "Time",
        (DatabaseEngine.Postgres, "character" or "bpchar") => "Text",
        _ => Opaque,
    };
}
