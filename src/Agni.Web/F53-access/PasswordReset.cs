namespace Agni.Web.Access;

internal sealed record PasswordReset(long Person, Guid CredentialVersion, DateTimeOffset Issued);
