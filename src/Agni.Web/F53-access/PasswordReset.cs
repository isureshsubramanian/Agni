namespace Agni.Web.Access;

internal sealed record PasswordReset(string Account, Guid CredentialVersion);
