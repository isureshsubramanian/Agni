using System.Data.Common;

namespace Agni.Runtime;

public sealed partial class AgniDatabase
{
    public Task<bool> ReachesAsync(CancellationToken cancellationToken)
    {
        if (session.TestConnection is not null)
        {
            return Task.FromResult(!session.Ended);
        }

        return Task.Run(() => AskAsync(cancellationToken), CancellationToken.None);
    }

    private async Task<bool> AskAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using DbConnection connection = await session.Driver.OpenConnection(session.ReadAddress, cancellationToken).ConfigureAwait(false);
            if (session.Driver.Engine == "sqlite" && Path.IsPathFullyQualified(connection.DataSource) && !File.Exists(connection.DataSource))
            {
                return false;
            }

            using var interrupt = session.Driver.Interrupt(connection, cancellationToken);
            await using DbCommand question = connection.CreateCommand();
            question.CommandText = session.Driver.Engine == "sqlite" ? "select count(*) from sqlite_master" : "select 1";
            await question.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception error) when (DatabaseErrors.Known(error) || error is InvalidOperationException)
        {
            return false;
        }
    }
}
