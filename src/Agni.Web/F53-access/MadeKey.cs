namespace Agni.Web.Access;

internal sealed record MadeKey(KeyChange Change, ProgramKeyEntry? Key = null, string? Secret = null);
