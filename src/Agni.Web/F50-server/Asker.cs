namespace Agni.Web;

internal sealed record Asker(PersonSession? Person, ProgramKey? Key, bool KeyGiven)
{
    public string? User => Person?.User ?? (Key?.Number is { } number ? "key " + number : null);
}
