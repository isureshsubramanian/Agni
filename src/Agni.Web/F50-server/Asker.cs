namespace Agni.Web;

internal sealed record Asker(PersonSession? Person, ProgramKey? Key, bool KeyGiven)
{
    public string? User => Person?.User;
}
