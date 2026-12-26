namespace Agni.Web.Access;

internal sealed record SignInExtras(string? KnownBrowser = null, string? Puzzle = null, string? Solution = null)
{
    public override string ToString() => nameof(SignInExtras);
}
