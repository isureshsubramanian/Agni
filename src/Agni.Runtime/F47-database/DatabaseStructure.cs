using System.Data.Common;

namespace Agni.Runtime;

public sealed record DatabaseColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DatabaseShape(IReadOnlyList<string> Values, IReadOnlyList<DatabaseColumn> Columns);

public static class DatabaseStructure
{
    public static Task<(DatabaseShape? Shape, DatabaseFailure? Failure)> Describe(DbConnection connection, string engine, string sent, bool isChange, int values, CancellationToken cancellationToken) =>
        throw new NotSupportedException();
}
