namespace AgniWeb.Front;

internal sealed class AddressBook
{
    private readonly Dictionary<(string Method, string Path), SiteAddress> addresses;

    private AddressBook(Dictionary<(string Method, string Path), SiteAddress> addresses) => this.addresses = addresses;

    public static (AddressBook Book, IReadOnlyList<string> Problems) Read(Site site)
    {
        ArgumentNullException.ThrowIfNull(site);
        Dictionary<(string Method, string Path), SiteAddress> found = [];
        foreach (SiteAddress address in site.Addresses)
        {
            found[(address.Method, address.Path)] = address;
        }

        return (new AddressBook(found), []);
    }

    public SiteAddress? Find(string method, string path) => addresses.GetValueOrDefault((method, path));
}
