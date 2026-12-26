namespace Agni.Web;

internal static class PretendedSites
{
    private static readonly AsyncLocal<Func<string, Outgoing>?> s_now = new();

    public static Func<string, Outgoing>? Now
    {
        get => s_now.Value;
        set => s_now.Value = value;
    }
}
