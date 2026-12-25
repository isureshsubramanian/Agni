using Agni.Diagnostics;

namespace Agni.Semantics;

public static class OwnerSql
{
    public static OwnerSqlResult Check(string command, DatabaseEngine engine, OwnerDatabaseStructure structure, IReadOnlyList<OwnerRule> rules, OwnerAccess access, SourceLocation? location = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(structure);
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(access);
        try
        {
            var compiler = new OwnerSqlCompiler(engine, structure, rules, access);
            return compiler.Compile(command);
        }
        catch (OwnerSqlRefusal refusal)
        {
            if (location is null)
            {
                var source = new SourceFile("<database command>", command);
                location = new SourceLocation(source, source.FullSpan);
            }

            return new OwnerSqlResult(null, [], [new Diagnostic(refusal.Code, Severity.Error, refusal.Message, location)]);
        }
    }
}
