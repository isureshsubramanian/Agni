using System.Data.Common;
using Agni.Runtime;

namespace Agni.Sql;

public sealed partial class AgniDatabase
{
    private async Task<long> Many(DbConnection connection, DbTransaction transaction, LibraryCommand command,
        IReadOnlyList<object?[]> rows, long most, CancellationToken stop)
    {
        if (await Engine.TryLoadMany(session.Driver, connection, transaction, command, rows, most, seconds, stop).ConfigureAwait(false) is { } loaded)
        {
            return loaded;
        }

        await using DbCommand work = Prepare(connection, transaction, command.Sent);
        long changed = 0;
        foreach (object?[] row in rows)
        {
            stop.ThrowIfCancellationRequested();
            work.Parameters.Clear();
            AddValues(work.Parameters, row);
            changed += await ExecuteCount(work, stop).ConfigureAwait(false);
            if (changed > most)
            {
                break;
            }
        }

        return changed;
    }
}
