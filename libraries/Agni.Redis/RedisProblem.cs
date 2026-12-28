using System.Net.Sockets;
using System.Security.Authentication;
using Agni.Runtime;

namespace Agni.Redis;

internal sealed class RedisProblem(string kind, string message) : Exception(message)
{
    internal LibraryFailure Failure { get; } = new(kind, message);

    internal static RedisProblem Protocol() => new("ConnectionLost", "Redis returned an invalid or unexpected reply.");

    internal static RedisProblem Lost() => new("ConnectionLost", "The Redis connection was lost.");

    internal static RedisProblem Unreadable() => new("BadValue", "The stored value is not text or is larger than 1 MiB.");

    internal static RedisProblem WithoutLifetime() =>
        new("Other", "Redis changed the number but may not have set its lifetime. Check the rights of the Redis user.");

    internal static RedisProblem WithoutCount() =>
        new("Other", "Redis made the name with the number 0 but did not add to it. Check the rights of the Redis user.");

    internal static LibraryFailure Uncertain(LibraryFailure failure) => failure.Kind is "TimeLimit" or "ConnectionLost"
        ? new(failure.Kind, failure.Message + " The change may or may not have been made.")
        : failure;

    internal static RedisProblem Refused() => new("Refused", "Redis refused the operation.");

    internal static RedisProblem Blocked() => new("Blocked", "All Redis connections were busy.");

    internal static RedisProblem NotAllowed() => new("NotAllowed", "The Redis function or its arguments are invalid.");

    internal static bool IsExpected(Exception error) =>
        error is RedisProblem or OperationCanceledException or TimeoutException or IOException
            or SocketException or AuthenticationException or ObjectDisposedException;

    internal static LibraryFailure From(Exception error, CancellationToken cancellationToken, bool opening = false) => error switch
    {
        _ when cancellationToken.IsCancellationRequested || error is OperationCanceledException or TimeoutException =>
            new("TimeLimit", "The Redis operation was canceled or reached its time limit."),
        RedisProblem { Failure: { Kind: "Refused" } refused } when opening => new("CannotConnect", refused.Message),
        RedisProblem problem => problem.Failure,
        AuthenticationException => new("NotEncrypted", "Redis requires a trusted TLS connection."),
        _ when opening => new("CannotConnect", "The Redis connection could not be opened."),
        _ => new("ConnectionLost", "The Redis connection was lost."),
    };
}
