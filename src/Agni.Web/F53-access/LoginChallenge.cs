namespace Agni.Web.Access;

internal sealed record LoginChallenge(string Account, Guid ChallengeVersion, PasswordAttemptKeys Attempts);
