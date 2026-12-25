using System.Globalization;

namespace Agni.Semantics;

public static class WebSite
{
    public const string Start = "https://";

    public const int UsualPort = 443;

    public static string Listed(string host, int port) =>
        Start + host + (port == UsualPort ? string.Empty : ":" + port.ToString(CultureInfo.InvariantCulture));

    public static string? FromList(string entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!Uri.TryCreate(entry.Trim(), UriKind.Absolute, out Uri? address) || address.Scheme != Uri.UriSchemeHttps
            || address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0 || address.AbsolutePath != "/")
        {
            return null;
        }

        return Listed(address.IdnHost.ToLowerInvariant(), address.Port);
    }
}
