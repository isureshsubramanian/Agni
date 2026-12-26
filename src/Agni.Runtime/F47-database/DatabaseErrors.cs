using System.Data.Common;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;

namespace Agni.Runtime;

internal sealed class DatabaseProblem(DatabaseFailure failure) : Exception(failure.Message)
{
    internal DatabaseFailure Failure { get; } = failure;
}

internal static class DatabaseErrors
{
    internal static DatabaseProblem Stop(string kind, string message) => new(new DatabaseFailure(kind, message));

    internal static bool Known(Exception error) => error is DatabaseProblem or DbException or OperationCanceledException
        or TimeoutException or IOException or SocketException or AuthenticationException or InvalidOperationException
        or InvalidCastException or OverflowException or ArgumentException or NotSupportedException
        or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException
        || error is TargetInvocationException { InnerException: { } inner } && Known(inner);

    internal static DatabaseFailure From(Exception error, CancellationToken stop, bool opening = false)
    {
        if (error is TargetInvocationException { InnerException: { } cause })
        {
            return From(cause, stop, opening);
        }

        if (error is DatabaseProblem problem)
        {
            return problem.Failure;
        }

        if (stop.IsCancellationRequested || error is TimeoutException or OperationCanceledException || error.InnerException is TimeoutException && !opening)
        {
            return new("TimeLimit", "The time limit was reached. Try again or allow more time.");
        }

        if (error is TypeInitializationException or DllNotFoundException or EntryPointNotFoundException)
        {
            return new("CannotConnect", "The database driver could not be loaded here. Add it again with agni add, and copy the whole output folder with the program.");
        }

        for (Exception? inner = error; inner is not null; inner = inner.InnerException)
        {
            if (inner is AuthenticationException || inner.GetType().Namespace == "Npgsql" && inner.Message.Contains("SSL", StringComparison.OrdinalIgnoreCase))
            {
                return new("NotEncrypted", "Use a database with a trusted encrypted connection.");
            }
        }

        string kind = error switch
        {
            DbException { SqlState: { Length: > 0 } state } when error.GetType().Namespace == "Npgsql" => Postgres(state),
            DbException when Code(error, "SqliteErrorCode") is >= 0 and int lite => Lite(lite),
            DbException when error.GetType().Name == "SqlException" => Server(Code(error, "Number"), opening),
            _ when opening => "CannotConnect",
            DbException or IOException or SocketException => "ConnectionLost",
            _ => "Other",
        };

        return kind == "CannotConnect" && Code(error, "SqliteErrorCode") == 26 ? NoSqliteFile() : new(kind, kind switch
        {
            "TimeLimit" => "The time limit was reached. Try again or allow more time.",
            "Blocked" => "The database was busy. Try again.",
            "NotAllowed" => "Ask the database administrator to allow this operation.",
            "CannotConnect" => "Check the database connection and try again.",
            "NotEncrypted" => "Use a database with a trusted encrypted connection.",
            "Refused" => $"The database refused the command. Check its rules and try again.{CodeOf(error)}",
            "ConnectionLost" => "The database connection was lost. Reconnect and try again.",
            _ => $"The database command failed. Check the database and try again.{CodeOf(error)}",
        });
    }

    internal static DatabaseFailure NoSqliteFile() =>
        new("CannotConnect", "The file that the database address names is not an SQLite database. Check the path in the address.");

    internal static async ValueTask Dispose(IAsyncDisposable resource)
    {
        try
        {
            await resource.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception error) when (Known(error))
        {
        }
    }

    internal static string CodeOf(Exception error) => error switch
    {
        DbException { SqlState: { Length: > 0 } state } when error.GetType().Namespace == "Npgsql" => $" Database code {state}.",
        DbException when Code(error, "SqliteExtendedErrorCode") is >= 0 and int lite => $" Database code {lite}.",
        DbException when error.GetType().Name == "SqlException" => $" Database code {Code(error, "Number")}.",
        _ => string.Empty,
    };

    internal static int Code(Exception error, string property) =>
        error.GetType().GetProperty(property)?.GetValue(error) is int code ? code : -1;

    private static string Postgres(string state) => state switch
    {
        "57014" => "TimeLimit",
        "40P01" or "40001" or "55P03" => "Blocked",
        "42501" or "25006" => "NotAllowed",
        "28P01" or "28000" or "3D000" => "CannotConnect",
        "57P01" or "57P02" or "57P03" => "ConnectionLost",
        _ when state.StartsWith("23", StringComparison.Ordinal) || state.StartsWith("22", StringComparison.Ordinal) => "Refused",
        _ when state.StartsWith("08", StringComparison.Ordinal) => "ConnectionLost",
        _ => "Other",
    };

    private static string Lite(int code) => code switch
    {
        5 or 6 => "Blocked",
        8 or 23 => "NotAllowed",
        9 => "TimeLimit",
        14 or 26 => "CannotConnect",
        19 => "Refused",
        _ => "Other",
    };

    private static string Server(int number, bool opening) => number switch
    {
        -2 => "TimeLimit",
        1205 or 1222 or 3960 => "Blocked",
        229 or 230 or 262 or 3906 => "NotAllowed",
        18456 or 4060 => "CannotConnect",
        -2146893019 or -2146893022 or -2146762487 or -2146762481 => "NotEncrypted",
        515 or 547 or 2601 or 2627 or 2628 or 8152 or 220 or 8115 or 245 or 8114 => "Refused",
        596 or 6005 or 10053 or 10054 or 121 or 232 => "ConnectionLost",
        _ => opening ? "CannotConnect" : number is 0 or < 20 ? "ConnectionLost" : "Other",
    };
}
