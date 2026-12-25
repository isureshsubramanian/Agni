namespace Agni.Semantics;

internal static class OwnerSqlTables
{
    internal static IReadOnlyCollection<string> Used(string command, DatabaseEngine engine, OwnerDatabaseStructure structure)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        OwnerRule[] every = [.. structure.Tables.Where(static table => !table.View && !table.Name.StartsWith("agni_", StringComparison.OrdinalIgnoreCase))
            .Select(static table => new SharedTable(table.Name))];
        try
        {
            var compiler = new OwnerSqlCompiler(engine, structure with { CompanyColumn = null }, every, new OwnerAccess(false, true, [], [])) { Seen = seen };
            compiler.Compile(command);
        }
        catch (OwnerSqlRefusal)
        {
        }

        return seen;
    }
}
