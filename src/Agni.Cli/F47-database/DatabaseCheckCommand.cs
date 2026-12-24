using System.Data.Common;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using CheckedProgram = Agni.Semantics.CheckedProgram;
using SourceLocation = Agni.Diagnostics.SourceLocation;

namespace Agni.Cli;

internal static class DatabaseCheckCommand
{
    private sealed record CommandProblem(Diagnostic Diagnostic, string Written);

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ProjectPackages? project = ProjectTarget.Project;
        SourceFile entry = new(source.Path, source.Text);
        List<Diagnostic> diagnostics = [];
        List<CommandProblem> problems = [];
        string[] setup = [];
        string? advice = null;

        if (project?.Project.Database is not { } database)
        {
            diagnostics.Add(At(DiagnosticCodes.DatabaseProjectRequired, entry));
        }
        else
        {
            CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, source.Text, stop).ConfigureAwait(false);
            diagnostics.AddRange(program.AllDiagnostics);
            if (!program.HasErrors)
            {
                string engine = ProjectDatabaseSettings.EngineName(database.Engine);
                var described = new Dictionary<(SqlUse, string), DescribedCommand>();
                try
                {
                    (DbConnection? connection, DatabaseFailure? failure) = await DatabaseDriver.Connect(
                        engine, Environment.GetEnvironmentVariable("DATABASE_URL"), stop).ConfigureAwait(false);
                    await using (connection)
                    {
                        if (connection is null || failure is not null)
                        {
                            diagnostics.Add(NotConnected(entry, failure));
                        }
                        else
                        {
                            foreach (CheckedFile file in ProgramCommands.InFileOrder(program))
                            {
                                foreach (DatabaseCommandUse use in file.DatabaseCommands)
                                {
                                    string? problem = await DescribeAsync(connection, engine, database.Engine, use, described, stop).ConfigureAwait(false);
                                    if (problem is not null)
                                    {
                                        var diagnostic = new Diagnostic(DiagnosticCodes.DatabaseCommandMismatch.Code, Severity.Error, problem,
                                            new SourceLocation(file.Tree.File, use.Span));
                                        problems.Add(new CommandProblem(diagnostic, use.Written));
                                    }
                                }
                            }

                            if (database.Changes && !await HasChangeRecordAsync(connection, engine, stop).ConfigureAwait(false))
                            {
                                diagnostics.Add(At(DiagnosticCodes.DatabaseChangeRecordRequired, entry));
                                setup = ChangeRecordSetup(engine);
                            }

                            advice = await AdviceAsync(connection, engine, stop).ConfigureAwait(false);
                        }
                    }
                }
                catch (Exception exception) when (exception is DbException or IOException or InvalidOperationException or TimeoutException)
                {
                    stop.ThrowIfCancellationRequested();
                    diagnostics.Add(NotConnected(entry, null));
                }

                if (diagnostics.All(static d => d.Severity != Severity.Error) && problems.Count == 0)
                {
                    var description = new DatabaseDescription(database.Engine, database.Changes,
                        [.. described.Values.OrderBy(static command => command.Use == SqlUse.Read ? "read" : "change", StringComparer.Ordinal)
                            .ThenBy(static command => command.Written, StringComparer.Ordinal)]);
                    try
                    {
                        await SaveAsync(ProjectDatabaseSettings.PathFor(project.FullPath), description.ToText(), stop).ConfigureAwait(false);
                    }
                    catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                    {
                        diagnostics.Add(At(DiagnosticCodes.DatabaseDescriptionNotWritten, entry));
                    }
                }
            }
        }

        bool failed = diagnostics.Any(static d => d.Severity == Severity.Error) || problems.Count > 0;
        int code = failed ? ExitCodes.Failures : ExitCodes.Success;
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "database check", source.Path, failed ? "errors" : "checked", code,
                [.. diagnostics, .. problems.Select(static problem => problem.Diagnostic)], [], writer =>
                {
                    writer.WriteStartArray("commandProblems");
                    foreach (CommandProblem problem in problems)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("file", ShownPaths.Source(problem.Diagnostic.Location.File.Path));
                        writer.WriteNumber("line", problem.Diagnostic.Location.Start.Line);
                        writer.WriteString("command", problem.Written);
                        writer.WriteString("reason", problem.Diagnostic.Message);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteStartArray("setup");
                    foreach (string statement in setup)
                    {
                        writer.WriteStringValue(statement);
                    }

                    writer.WriteEndArray();
                    if (advice is not null)
                    {
                        writer.WriteString("recommendation", advice);
                    }
                }, stop).ConfigureAwait(false);
        }
        else
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], stop).ConfigureAwait(false);
            foreach (CommandProblem problem in problems)
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, [problem.Diagnostic], [], stop).ConfigureAwait(false);
                await error.WriteLineAsync(problem.Written.AsMemory(), stop).ConfigureAwait(false);
            }

            foreach (string statement in setup)
            {
                await error.WriteLineAsync(statement.AsMemory(), stop).ConfigureAwait(false);
            }

            if (!failed)
            {
                await output.WriteLineAsync("Checked the database commands and saved agni.database.json.".AsMemory(), stop).ConfigureAwait(false);
            }

            if (advice is not null)
            {
                await output.WriteLineAsync(advice.AsMemory(), stop).ConfigureAwait(false);
            }
        }

        return code;
    }

    private static async Task<string?> DescribeAsync(DbConnection connection, string engine, DatabaseEngine kind, DatabaseCommandUse use,
        Dictionary<(SqlUse, string), DescribedCommand> described, CancellationToken stop)
    {
        (SqlUse, string) key = (use.Use, use.Written);
        Dictionary<int, bool> lists = [];
        string[] types = [.. use.Values];
        for (int i = 0; i < types.Length; i++)
        {
            if (types[i] is "List<Int>" or "List<Text>")
            {
                bool numbers = types[i] == "List<Int>";
                lists.Add(i + 1, numbers);
                types[i] = numbers ? "Int" : "Text";
            }
        }

        (SqlCommandText? sent, SqlProblem? problem) = SqlCommands.Check(use.Written, use.Use, kind, lists);
        if (sent is null)
        {
            return problem?.Message ?? "Check the SQL command.";
        }

        if (!described.TryGetValue(key, out DescribedCommand? command))
        {
            SqlCommandText? scalar = lists.Count == 0 ? sent : SqlCommands.Check(use.Written, use.Use, kind).Command;
            if (scalar is null)
            {
                return "Check the values used in the SQL command.";
            }

            (DatabaseShape? shape, DatabaseFailure? failure) = await DatabaseStructure.Describe(
                connection, engine, scalar.Sent, use.Use == SqlUse.Change, scalar.Values, stop).ConfigureAwait(false);
            if (shape is null)
            {
                return failure?.Message ?? "Check the SQL command against the database.";
            }

            command = new DescribedCommand(use.Written, use.Use, shape.Values,
                [.. shape.Columns.Select(static column => new DescribedColumn(column.Name, column.Type, column.MayBeEmpty))]) { Sent = scalar.Sent };
            described.Add(key, command);
        }

        return DatabaseFit.Problem(command, kind, types, use.Fields);
    }

    private static async Task<bool> HasChangeRecordAsync(DbConnection connection, string engine, CancellationToken stop)
    {
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = engine switch
        {
            "postgresql" => "select 1 where to_regclass('agni_changes') is not null",
            "sqlserver" => "select 1 where object_id('agni_changes', 'U') is not null",
            _ => "select 1 from sqlite_schema where type = 'table' and name = 'agni_changes' collate nocase",
        };
        return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is not (null or DBNull);
    }

    private static string[] ChangeRecordSetup(string engine)
    {
        string text = engine == "sqlserver" ? "nvarchar(max)" : "text";
        string create = $"create table agni_changes (at_ms bigint not null, command {text} not null, rows_changed bigint not null, changed_by {text} not null)";
        const string grant = "grant select, insert on agni_changes to agni_app";
        return engine switch
        {
            "sqlite" => [create,
                "create trigger agni_changes_keep before delete on agni_changes begin select raise(abort, 'kept'); end",
                "create trigger agni_changes_same before update on agni_changes begin select raise(abort, 'kept'); end"],
            "sqlserver" => [create, "create user agni_app for login agni_app", grant],
            _ => [create, grant],
        };
    }

    private static async Task<string?> AdviceAsync(DbConnection connection, string engine, CancellationToken stop)
    {
        await using DbCommand command = connection.CreateCommand();
        switch (engine)
        {
            case "sqlserver":
                command.CommandText = "select is_read_committed_snapshot_on from sys.databases where database_id = db_id()";
                return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is false
                    ? "Ask the database owner to switch on READ_COMMITTED_SNAPSHOT so readers do not wait for changes."
                    : null;
            case "sqlite":
                command.CommandText = "pragma journal_mode";
                return await command.ExecuteScalarAsync(stop).ConfigureAwait(false) is string mode
                    && !mode.Equals("wal", StringComparison.OrdinalIgnoreCase)
                    ? "Ask the database owner to switch SQLite to write-ahead log mode."
                    : null;
            default:
                return null;
        }
    }

    private static async Task SaveAsync(string path, string text, CancellationToken stop)
    {
        if (File.Exists(path) && string.Equals(await File.ReadAllTextAsync(path, stop).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            return;
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, text, stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static Diagnostic NotConnected(SourceFile file, DatabaseFailure? failure) =>
        new(DiagnosticCodes.DatabaseCheckConnection.Code, Severity.Error,
            failure is null ? "The connection to the database was lost while checking. Run the command again."
                : $"Agni could not open the database that DATABASE_URL names ({failure.Kind}). {failure.Message}",
            new SourceLocation(file, new TextSpan(0, 0)));

    private static Diagnostic At(DiagnosticCodeInfo code, SourceFile file) =>
        new(code.Code, Severity.Error, code.Explanation, new SourceLocation(file, new TextSpan(0, 0)));
}
