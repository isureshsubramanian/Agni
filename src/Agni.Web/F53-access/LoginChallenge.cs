namespace Agni.Web.Access;

internal sealed record LoginChallenge(long Person, Guid ChallengeVersion, PasswordAttemptKeys Attempts);
