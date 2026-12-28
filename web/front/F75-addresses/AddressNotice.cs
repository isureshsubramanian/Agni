using AgniWatch.Addresses;

namespace AgniWeb.Front;

internal static class AddressNotice
{
    public static async Task WriteAsync(StartOrder order, Settings settings, int port, TextWriter screen, CancellationToken cancellationToken)
    {
        AddressList list = new(port, order.Folder, [.. order.Site.Addresses, Vitals.Health]);
        if (!await AddressFiles.WriteAsync(Path.Combine(order.Folder, settings.LogFolder), list, cancellationToken).ConfigureAwait(false))
        {
            await screen.WriteLineAsync(
                "The website goes on, but could not write its address list. Check that the log folder is private and writable and the list fits within 1,000 addresses and 16 MB.".AsMemory(),
                cancellationToken).ConfigureAwait(false);
        }
    }
}
