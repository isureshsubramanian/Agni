using Agni.Semantics;

namespace Agni.Cli;

internal static class ProjectDatabaseSettings
{
    public static DatabaseSettings? Load(ProjectFile? project)
    {
        if (project?.Database is not { } database)
        {
            return null;
        }

        DatabaseDescription? description = null;
        try
        {
            string text = File.ReadAllText(PathFor(project.Path));
            (description, _) = DatabaseDescription.Read(text);
            if (description is null)
            {
                throw new IOException("Run agni database check to rebuild agni.database.json.");
            }
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
        }
        catch (UnauthorizedAccessException)
        {
            throw new IOException("Allow Agni to read agni.database.json.");
        }
        catch (IOException)
        {
            throw new IOException("Check that Agni can read agni.database.json, then run agni database check.");
        }

        return new DatabaseSettings(database.Engine, database.Changes, description);
    }

    public static string PathFor(string projectPath) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(projectPath))!, DatabaseDescription.FileName);

    public static string? ListedDriver(ProjectFile? project)
    {
        string? driver = project?.Database?.Engine switch
        {
            DatabaseEngine.Sqlite => "Microsoft.Data.Sqlite",
            DatabaseEngine.Postgres => "Npgsql",
            DatabaseEngine.SqlServer => "Microsoft.Data.SqlClient",
            _ => null,
        };
        return project?.Packages.FirstOrDefault(p => p.Name.Equals(driver, StringComparison.OrdinalIgnoreCase))?.Name;
    }

    public static string EngineName(DatabaseEngine engine) => engine switch
    {
        DatabaseEngine.Sqlite => "sqlite",
        DatabaseEngine.Postgres => "postgresql",
        DatabaseEngine.SqlServer => "sqlserver",
        _ => throw new ArgumentOutOfRangeException(nameof(engine)),
    };
}
