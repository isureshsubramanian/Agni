using System.Globalization;
using System.Net;

namespace Agni.Web;

internal static class WebAddressText
{
    private const int LongestName = 253;

    private const int LongestLabel = 63;

    public static IPAddress? Address(string text) =>
        IPAddress.TryParse(text, out IPAddress? address)
        && (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetworkV6 || address.ScopeId == 0)
        && string.Equals(address.ToString(), text, StringComparison.Ordinal) ? address : null;

    public static IPEndPoint? Endpoint(string text)
    {
        int colon = text.LastIndexOf(':');
        if (colon <= 0)
        {
            return null;
        }

        string host = text[..colon];
        string port = text[(colon + 1)..];
        bool bracketed = host.StartsWith('[') && host.EndsWith(']');
        IPAddress? address = Address(bracketed ? host[1..^1] : host);
        if (address is null || bracketed != (address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6))
        {
            return null;
        }

        bool plain = int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out int number)
            && string.Equals(number.ToString(CultureInfo.InvariantCulture), port, StringComparison.Ordinal);
        return plain && number is >= 1 and <= IPEndPoint.MaxPort ? new IPEndPoint(address, number) : null;
    }

    public static string? HostNameProblem(string name)
    {
        if (name.Contains('*', StringComparison.Ordinal))
        {
            return "a site name is one exact host name, without a wildcard";
        }

        if (string.Equals(name, WebSettingNames.ThisComputerName, StringComparison.Ordinal))
        {
            return null;
        }

        string[] labels = name.Split('.');
        bool fits = name.Length <= LongestName && labels.Length >= 2 && labels.All(IsLabel) && !labels[^1].All(char.IsAsciiDigit);
        return fits ? null : "a site name is a host name in small letters, such as shop.example.com";
    }

    private static bool IsLabel(string label) =>
        label.Length is > 0 and <= LongestLabel && label[0] != '-' && label[^1] != '-'
        && label.All(static letter => char.IsAsciiDigit(letter) || char.IsAsciiLetterLower(letter) || letter == '-');
}
