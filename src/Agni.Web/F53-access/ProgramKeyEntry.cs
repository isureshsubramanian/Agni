namespace Agni.Web.Access;

internal sealed record ProgramKeyEntry(Guid Id, long Person, string Name, DateTimeOffset Created, DateTimeOffset Expires, IReadOnlyList<string> Rights)
{
    internal string Number => Id.ToString("N");
}
