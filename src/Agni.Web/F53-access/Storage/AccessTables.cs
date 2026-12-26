using System.Collections.Immutable;
using System.Text;

namespace Agni.Web.Access;

public static class AccessTables
{
    public const int Version = 1;
    public const string PrintCommand = "agni web tables";

    internal static ImmutableArray<AccessTable> Tables { get; } =
    [
        new("agni_schema_version", ["version", "applied_at"], ReadOnly: true),
        new("agni_people", ["person_number", "person_id", "account_name", "password_hash", "sealed_phone", "last_phone_step",
            "credential_version", "challenge_version", "created_at"]),
        new("agni_recovery_codes", ["person_number", "code_hash"]),
        new("agni_sessions", ["session_hash", "person_number", "started_at", "used_at", "expires_at", "device_key",
            "pending_phone", "pending_phone_version", "pending_phone_until"]),
        new("agni_sign_in_challenges", ["challenge_hash", "person_number", "challenge_version", "network_counter_key",
            "account_counter_key", "expires_at"]),
        new("agni_slow_down_counters", ["counter_key", "tries", "blocked_until", "expires_at"]),
        new("agni_cookie_keys", ["key_id", "sealed_key", "created_at", "expires_at"]),
        new("agni_reset_codes", ["code_hash", "person_number", "credential_version", "issued_at", "expires_at", "used_at"]),
        new("agni_program_keys", ["key_hash", "key_id", "person_number", "key_name", "created_at", "expires_at", "revoked_at"]),
        new("agni_program_key_rights", ["key_hash", "right_name"]),
        new("agni_person_roles", ["person_number", "role_name", "customer_number", "assigned_at"]),
    ];

    public static string Script(AccessDatabase database) => UpgradeScript(database, 0);

    public static string UpgradeScript(AccessDatabase database, int installedVersion)
    {
        ImmutableArray<string> versions = Versions(database);
        if (installedVersion < 0 || installedVersion > versions.Length)
            throw new ArgumentOutOfRangeException(nameof(installedVersion), "Choose a version between 0 and " + versions.Length + ".");

        var script = new StringBuilder(Header(database, installedVersion));
        for (int index = installedVersion; index < versions.Length; index++)
            script.Append('\n').Append(versions[index]);

        return script.ToString();
    }

    public static string Rights(AccessDatabase database)
    {
        IEnumerable<string> written = Tables.Where(table => !table.ReadOnly).Select(table => table.Name);
        IEnumerable<string> read = Tables.Where(table => table.ReadOnly).Select(table => table.Name);
        return database switch
        {
            AccessDatabase.PostgreSql =>
                "GRANT USAGE ON SCHEMA <schema> TO <program account>;\n" +
                $"GRANT SELECT ON {string.Join(", ", read)} TO <program account>;\n" +
                $"GRANT SELECT, INSERT, UPDATE, DELETE ON {string.Join(", ", written)} TO <program account>;",
            AccessDatabase.SqlServer => string.Join("\n",
                read.Select(table => $"GRANT SELECT ON {table} TO <program account>;")
                    .Concat(written.Select(table => $"GRANT SELECT, INSERT, UPDATE, DELETE ON {table} TO <program account>;"))),
            _ => "Read and write access to the database file and to its -wal and -shm files in the same folder. SQLite has no accounts."
        };
    }

    internal static ImmutableArray<string> Versions(AccessDatabase database) => database switch
    {
        AccessDatabase.PostgreSql => [PostgresTables.Version1],
        AccessDatabase.SqlServer => [SqlServerTables.Version1],
        AccessDatabase.Sqlite => [SqliteTables.Version1],
        _ => throw new ArgumentOutOfRangeException(nameof(database))
    };

    internal static string Name(AccessDatabase database) => database switch
    {
        AccessDatabase.PostgreSql => "PostgreSQL",
        AccessDatabase.SqlServer => "SQL Server",
        _ => "SQLite"
    };

    private static string Header(AccessDatabase database, int installedVersion)
    {
        var header = new StringBuilder();
        header.Append("-- Agni login tables for ").Append(Name(database)).Append(", from version ").Append(installedVersion)
            .Append(" to version ").Append(Version).Append(".\n");
        header.Append("-- Printed by: ").Append(PrintCommand).Append('\n');
        header.Append("-- Run this once as the owner of the database, before the program starts. The program never creates or changes tables.\n");
        header.Append("-- Published versions never change; a newer version adds its own upgrade part after them.\n");
        header.Append("-- Every time is whole milliseconds since 1970-01-01 in world time (UTC).\n");
        header.Append("-- The program's own database account needs only these rights, and no right to create, change or drop tables:\n");
        foreach (string line in Rights(database).Split('\n'))
            header.Append("--   ").Append(line).Append('\n');

        return header.ToString();
    }
}
