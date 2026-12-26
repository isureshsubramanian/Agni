namespace Agni.Web.Access;

internal sealed record PasswordAttempt(
    AccessStatus Status, AccessAccount? Account = null, PasswordAttemptKeys? Keys = null, TimeSpan RetryAfter = default,
    SignInPuzzle? Puzzle = null);
