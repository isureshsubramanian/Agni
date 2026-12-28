using AgniWatch.Addresses;

namespace AgniWeb.Front;

internal static class AddressNotice
{
    public static ListedAddress Listed(SiteAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return new(address.Method, address.Path, address.Access, [.. address.Takes.Select(Listed)], [.. address.Gives.Select(Listed)], address.MostBytes);
    }

    private static ListedField Listed(Field field) => new(field.Name, field.Kind, field.Least, field.Most, field.Personal);

    public static async Task WriteAsync(StartOrder order, Settings settings, int port, TextWriter screen, CancellationToken cancellationToken)
    {
        AddressList list = new(port, order.Folder, [.. order.Site.Addresses.Append(Vitals.Health).Select(Listed)]);
        if (!await AddressFiles.WriteAsync(Path.Combine(order.Folder, settings.LogFolder), list, cancellationToken).ConfigureAwait(false))
        {
            await screen.WriteLineAsync(
                "The website goes on, but could not write its address list. Check that the log folder is private and writable and the list fits within 1,000 addresses and 16 MB.".AsMemory(),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
