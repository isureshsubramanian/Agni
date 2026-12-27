using System.Data.Common;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using Agni.Runtime;

namespace Agni.Sql;

internal sealed class DatabaseProblem(LibraryFailure failure) : Exception(failure.Message)
{
    internal LibraryFailure Failure { get; } = failure;
}

internal static class DatabaseErrors
{
    internal static DatabaseProblem Stop(string kind, string message) => new(new LibraryFailure(kind, message));

    internal static bool Known(Exception error) => error is DatabaseProblem or DbException or OperationCanceledException
        or TimeoutException or IOException or SocketException or AuthenticationException or InvalidOperationException
        or InvalidCastException or OverflowException or ArgumentException or NotSupportedException
        or TypeInitializationException or DllNotFoundException or EntryPointNotFoundException
        || error is TargetInvocationException { InnerException: { } inner } && Known(inner);

    internal static LibraryFailure From(SqlEngine engine, Exception error, CancellationToken stop, bool opening = false)
    {
        if (error is TargetInvocationException { InnerException: { } cause })
        {
            return From(engine, cause, stop, opening);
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
            if (inner is AuthenticationException || engine.EncryptionError(inner))
            {
                return new("NotEncrypted", "Use a database with a trusted encrypted connection.");
            }
        }

        string kind = engine.FailureKind(error, opening) ?? error switch
        {
            _ when opening => "CannotConnect",
            DbException or IOException or SocketException => "ConnectionLost",
            _ => "Other",
        };

        return new(kind, kind switch
        {
            "TimeLimit" => "The time limit was reached. Try again or allow more time.",
            "Blocked" => "The database was busy. Try again.",
            "NotAllowed" => "Ask the database administrator to allow this operation.",
            "CannotConnect" => "Check the database connection and try again.",
            "NotEncrypted" => "Use a database with a trusted encrypted connection.",
            "Refused" => $"The database refused the command. Check its rules and try again.{engine.FailureCode(error)}",
            "ConnectionLost" => "The database connection was lost. Reconnect and try again.",
            _ => $"The database command failed. Check the database and try again.{engine.FailureCode(error)}",
        });
    }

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
}
