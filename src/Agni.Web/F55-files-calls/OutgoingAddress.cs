namespace Agni.Web;

internal static class OutgoingAddress
{
    internal static Uri Origin(string site)
    {
        if (!Uri.TryCreate(site, UriKind.Absolute, out Uri? address) ||
            address.Scheme != Uri.UriSchemeHttps || address.HostNameType == UriHostNameType.Unknown ||
            address.UserInfo.Length != 0 || address.AbsolutePath != "/" ||
            address.Query.Length != 0 || address.Fragment.Length != 0 ||
            site.IndexOfAny(['\\', '@', '#', '?', '%']) >= 0 || site.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("An outgoing site must be an HTTPS origin.");
        }

        return new Uri(address.GetLeftPart(UriPartial.Authority));
    }

    internal static Uri Build(Uri origin, IEnumerable<string> path, IEnumerable<KeyValuePair<string, string>>? query)
    {
        string segments = string.Join('/', path.Select(static value =>
        {
            if (value is "." or "..")
            {
                throw new ArgumentException("An outgoing path contains a dot segment.");
            }

            return Uri.EscapeDataString(value);
        }));

        string parameters = query is null ? string.Empty : string.Join('&',
            query.Select(static pair => Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value)));
        return new Uri(origin.GetLeftPart(UriPartial.Authority) + "/" + segments +
            (parameters.Length == 0 ? string.Empty : "?" + parameters));
    }
}
