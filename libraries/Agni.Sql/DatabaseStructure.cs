using System.Data.Common;
using System.Xml;
using Agni.Runtime;

namespace Agni.Sql;

public sealed record DatabaseColumn(string Name, string Type, bool MayBeEmpty);

public sealed record DatabaseShape(IReadOnlyList<string> Values, IReadOnlyList<DatabaseColumn> Columns);

public static partial class DatabaseStructure
{
    public static async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> Describe(
        DbConnection connection, SqlEngine engine, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentOutOfRangeException.ThrowIfNegative(values);

        if (engine.Tokens(sent).Any(static token => token.Value is ";" or "--" or "/\u002A")
            || !engine.CommandAllowed(sent, isChange))
        {
            return (null, new LibraryFailure("NotAllowed", "Write one select, insert, update or delete command."));
        }

        try
        {
            return await engine.DescribeShape(connection, sent, isChange, values, alreadyChecked, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is DbException or InvalidOperationException or NotSupportedException or XmlException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return (null, engine.ShapeError(exception)
                ?? new LibraryFailure("StructureChanged", $"The database does not accept this command. Check the names of its tables and columns, and what this account may use.{engine.FailureCode(exception)}"));
        }
    }

    public static async Task<(DatabaseShape? Shape, LibraryFailure? Failure)> DescribeGuarded(
        DbConnection connection, SqlEngine engine, string sent, bool isChange, int values, bool alreadyChecked, CancellationToken cancellationToken, int seconds = 30)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var clock = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        clock.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using CancellationTokenRegistration interrupt = engine.Interrupt(connection, seconds, clock.Token);
            return await Describe(connection, engine, sent, isChange, values, alreadyChecked, clock.Token).ConfigureAwait(false);
        }
        catch (DatabaseProblem problem)
        {
            return (null, problem.Failure);
        }
        catch (OperationCanceledException) when (clock.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return (null, new LibraryFailure("TimeLimit",
                $"Agni could not check this command within {seconds} seconds. Simplify the command, or check it by hand."));
        }
    }
}
