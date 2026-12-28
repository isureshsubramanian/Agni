namespace AgniWeb.Front;

internal static class StartCheck
{
    public static (Settings Settings, IReadOnlyList<string> Problems) Check(StartOrder order, IReadOnlyDictionary<string, string> environment)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(environment);
        return (new Settings(), []);
    }
}
