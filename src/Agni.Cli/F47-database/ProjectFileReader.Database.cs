using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Cli;

public static partial class ProjectFileReader
{
    private const string DatabaseSection = "database";

    private const string DatabaseKindHint = "Set kind to \"sqlite\", \"postgresql\" or \"sqlserver\" under [database].";

    private static bool IsDatabaseCredential(string key) => key.ToLowerInvariant() is
        "address" or "url" or "database_url" or "database_test_url" or "password" or "connection_string" or "connection-string" or "connectionstring";

    private static void ReadDatabaseSetting(ReadState state, string key, int start, int keyEnd, int valueStart, int end)
    {
        if (IsDatabaseCredential(key))
        {
            state.Add(DiagnosticCodes.ProjectDatabaseCredentials, start, keyEnd, "Put the connection address in DATABASE_URL.");
            return;
        }

        if (key is not ("kind" or "changes"))
        {
            string nearest = CommandCatalog.EditDistance(key, "kind") <= CommandCatalog.EditDistance(key, "changes") ? "kind" : "changes";
            state.Add(DiagnosticCodes.ProjectDatabaseUnknownKey, start, keyEnd, $"Use {nearest} here. The settings under [database] are kind and changes.");
            return;
        }

        if (!state.DatabaseKeys.Add(key))
        {
            state.Add(DiagnosticCodes.ProjectFileWrittenTwice, start, keyEnd, $"Keep one {key} setting under [database].");
            return;
        }

        ReadOnlySpan<char> value = state.File.Text.AsSpan(valueStart, end - valueStart);
        if (key == "kind")
        {
            state.DatabaseEngine = value switch
            {
                "\"sqlite\"" => DatabaseEngine.Sqlite,
                "\"postgresql\"" => DatabaseEngine.Postgres,
                "\"sqlserver\"" => DatabaseEngine.SqlServer,
                _ => null,
            };

            if (state.DatabaseEngine is null)
            {
                state.Add(DiagnosticCodes.ProjectDatabaseKindInvalid, valueStart, end, DatabaseKindHint);
            }
        }
        else if (value is "true" or "false")
        {
            state.DatabaseChanges = value is "true";
        }
        else
        {
            state.Add(DiagnosticCodes.ProjectDatabaseChangesInvalid, valueStart, end, "Write changes = true or changes = false.");
        }
    }
}
