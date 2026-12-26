using System.Data.Common;
using System.Reflection;
using System.Text.Json.Nodes;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using CheckedProgram = Agni.Semantics.CheckedProgram;
using SourceLocation = Agni.Diagnostics.SourceLocation;

namespace Agni.Cli;

internal static class DatabaseCheckCommand
{
    private const string CultureSwitch = "System.Globalization.Invariant";

    private sealed record CommandProblem(Diagnostic Diagnostic, string Written);

    public static async Task<int> RunAsync(SingleFileCommands.SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ProjectPackages? project = ProjectTarget.Project;
        if (project?.Project.Database is { Engine: DatabaseEngine.SqlServer } && WithoutCultures)
        {
            return await RunWithCulturesAsync(output, error, stop).ConfigureAwait(false);
        }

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
                OwnerDatabaseStructure? structure = null;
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
                            IReadOnlySet<string> hidden = program.Files.Values.Any(static file => file.Routes.Count > 0)
                                ? await DatabaseTables.ReachingFrameworkAsync(connection, database.Engine, stop).ConfigureAwait(false)
                                : new HashSet<string>();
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
                                    else if (hidden.Count > 0 && SqlCommands.NameIn(use.Written, database.Engine, hidden) is { } behind)
                                    {
                                        problems.Add(new CommandProblem(new Diagnostic(RouteRuleCodes.FrameworkTableUsed.Code, Severity.Error,
                                            $"{behind} reaches a table whose name starts with agni_. Such tables belong to the framework, which keeps logins, sessions and the record of changes there. "
                                            + $"A command of a program with routes never reaches them, also not through {behind}. Read your own tables instead."
                                            + (database.Engine == DatabaseEngine.SqlServer
                                                ? " Agni says this too when the account of the check may not read how it is made: then a person gives that once with grant view definition to the account." : string.Empty),
                                            new SourceLocation(file.Tree.File, use.Span)), use.Written));
                                    }
                                }
                            }

                            await KeepOtherProgramsAsync(connection, engine, database.Engine, project.FullPath, described, stop).ConfigureAwait(false);
                            if (database.Changes && !await HasChangeRecordAsync(connection, engine, stop).ConfigureAwait(false))
                            {
                                diagnostics.Add(At(DiagnosticCodes.DatabaseChangeRecordRequired, entry));
                                setup = ChangeRecordSetup(engine);
                            }

                            advice = await AdviceAsync(connection, engine, stop).ConfigureAwait(false);
                            structure = program.Files.Values.Any(static file => file.Routes.Count > 0) || await HasTablesAsync(project.FullPath, stop).ConfigureAwait(false)
                                ? await DatabaseTables.ReadAsync(connection, engine, stop).ConfigureAwait(false)
                                : null;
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
                            .ThenBy(static command => command.Written, StringComparer.Ordinal)]) { Structure = structure };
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
                connection, engine, scalar.Sent, use.Use == SqlUse.Change, scalar.Values, alreadyChecked: false, stop).ConfigureAwait(false);
            if (shape is null)
            {
                return failure?.Message ?? "Check the SQL command against the database.";
            }

            command = Saved(use.Written, use.Use, scalar, shape);
            described.Add(key, command);
        }

        return DatabaseFit.Problem(command, kind, types, use.Fields);
    }

    private static async Task<bool> HasTablesAsync(string projectPath, CancellationToken stop)
    {
        string path = ProjectDatabaseSettings.PathFor(projectPath);
        return File.Exists(path) && DatabaseDescription.Read(await File.ReadAllTextAsync(path, stop).ConfigureAwait(false)).Description?.Structure is not null;
    }

    private static async Task KeepOtherProgramsAsync(DbConnection connection, string engine, DatabaseEngine kind, string projectPath,
        Dictionary<(SqlUse, string), DescribedCommand> described, CancellationToken stop)
    {
        string path = ProjectDatabaseSettings.PathFor(projectPath);
        if (!File.Exists(path) || DatabaseDescription.Read(await File.ReadAllTextAsync(path, stop).ConfigureAwait(false)).Description is not { } saved || saved.Engine != kind)
        {
            return;
        }

        foreach (DescribedCommand old in saved.Commands.Where(command => !described.ContainsKey((command.Use, command.Written))))
        {
            if (SqlCommands.Check(old.Written, old.Use, kind).Command is not { } scalar)
            {
                continue;
            }

            (DatabaseShape? shape, _) = await DatabaseStructure.Describe(
                connection, engine, scalar.Sent, old.Use == SqlUse.Change, scalar.Values, alreadyChecked: false, stop).ConfigureAwait(false);
            if (shape is not null)
            {
                described.Add((old.Use, old.Written), Saved(old.Written, old.Use, scalar, shape));
            }
        }
    }

    private static DescribedCommand Saved(string written, SqlUse use, SqlCommandText scalar, DatabaseShape shape) =>
        new(written, use, shape.Values, [.. shape.Columns.Select(static column => new DescribedColumn(column.Name, column.Type, column.MayBeEmpty))]) { Sent = scalar.Sent };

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
            "sqlserver" => [create, "create user agni_app for login agni_app", grant, "grant showplan to agni_app"],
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

    internal static bool WithoutCultures =>
        AppContext.TryGetSwitch(CultureSwitch, out bool invariant) && invariant
        && Assembly.GetEntryAssembly() == typeof(DatabaseCheckCommand).Assembly;

    internal static async Task<int> RunWithCulturesAsync(TextWriter output, TextWriter error, CancellationToken stop)
    {
        string tool = typeof(DatabaseCheckCommand).Assembly.Location;
        JsonNode settings = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(tool, ".runtimeconfig.json"), stop).ConfigureAwait(false))!;
        settings["runtimeOptions"]!["configProperties"]![CultureSwitch] = false;
        DirectoryInfo folder = Directory.CreateTempSubdirectory("agni-database-");
        try
        {
            string path = Path.Combine(folder.FullName, "agni.runtimeconfig.json");
            await File.WriteAllTextAsync(path, settings.ToJsonString(), stop).ConfigureAwait(false);
            return await ProgramRunner.RunAsync(DotnetHost.Executable(DotnetHost.Root()), "exec",
                ["--runtimeconfig", path, tool, .. Environment.GetCommandLineArgs().Skip(1)],
                new Dictionary<string, string>(), output, error, stop).ConfigureAwait(false);
        }
        finally
        {
            folder.Delete(recursive: true);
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
