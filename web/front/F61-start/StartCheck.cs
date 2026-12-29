using System.Globalization;
using System.Net;

namespace AgniWeb.Front;

internal static class StartCheck
{
    public static (Settings Settings, IReadOnlyList<string> Problems) Check(
        StartOrder order, IReadOnlyDictionary<string, string> environment, long? availableMemoryBytes = null)
    {
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(environment);
        List<string> problems = [];
        Settings settings = SettingsText.Read(order, problems);
        foreach ((string name, string value) in environment.OrderBy(static entry => entry.Key, StringComparer.Ordinal))
        {
            if (StartEnvironment.IsDangerous(name, value))
            {
                problems.Add($"The environment variable {StartEnvironment.DisplayName(name)} must be unset.");
            }
        }

        CheckMemory(settings, availableMemoryBytes ?? GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, problems);
        return (settings, problems);
    }

    public static string? JudgeDoors(IEnumerable<string> addresses, bool https = false)
    {
        ArgumentNullException.ThrowIfNull(addresses);
        using IEnumerator<string> doors = addresses.GetEnumerator();
        string scheme = https ? Uri.UriSchemeHttps : Uri.UriSchemeHttp;
        return doors.MoveNext() && IsLoopback(doors.Current, scheme) && !doors.MoveNext()
            ? null
            : $"The server must report exactly one {scheme.ToUpperInvariant()} address on a loopback IP.";
    }

    private static bool IsLoopback(string address, string scheme) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) &&
        uri.Scheme == scheme &&
        uri.Port > 0 &&
        uri.UserInfo.Length == 0 &&
        uri.PathAndQuery == "/" &&
        uri.Fragment.Length == 0 &&
        IPAddress.TryParse(uri.Host, out IPAddress? ip) &&
        IPAddress.IsLoopback(ip);

    private static void CheckMemory(Settings settings, long available, List<string> problems)
    {
        long front = 64L * 1024 * 1024;
        long connections = settings.Connections * 64L * 1024;
        long perCopy = (64L * 1024 * 1024) + (4L * (settings.BodyBytes + settings.AnswerBytes));
        long needed = front + connections + (settings.Copies * perCopy);
        if (needed <= available)
        {
            return;
        }

        long copiesThatFit = available > front + connections ? (available - front - connections) / perCopy : 0;
        string fit = copiesThatFit switch
        {
            0 => "No copies fit with these connection, body, and answer limits.",
            1 => "At most 1 copy fits with these connection, body, and answer limits.",
            _ => string.Create(CultureInfo.InvariantCulture, $"At most {copiesThatFit} copies fit with these connection, body, and answer limits."),
        };
        problems.Add(string.Create(CultureInfo.InvariantCulture, $"The memory estimate is {needed} bytes and only {available} bytes are available. {fit}"));
    }
}
