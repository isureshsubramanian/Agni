using System.Net;
using System.Net.Sockets;

namespace AgniWeb.Front;

internal sealed class DestinationSet
{
    private readonly IPAddress[] addresses;

    private DestinationSet(IPAddress[] addresses) => this.addresses = addresses;

    internal int Count => addresses.Length;
    internal IPAddress this[int index] => Copy(addresses[index]);

    internal static DestinationSet? Freeze(
        IEnumerable<IPAddress> resolved,
        Func<IPAddress, bool> approved,
        int maximum,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resolved);
        ArgumentNullException.ThrowIfNull(approved);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        cancellationToken.ThrowIfCancellationRequested();

        var snapshots = new List<IPAddress>();
        foreach (IPAddress? address in resolved)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (address is null || snapshots.Count == maximum)
            {
                return null;
            }

            snapshots.Add(Copy(address));
        }

        if (snapshots.Count == 0)
        {
            return null;
        }

        foreach (IPAddress snapshot in snapshots)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!approved(Copy(snapshot)))
            {
                return null;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new([.. snapshots]);
    }

    private static IPAddress Copy(IPAddress source)
    {
        byte[] bytes = source.GetAddressBytes();
        return source.AddressFamily == AddressFamily.InterNetworkV6
            ? new IPAddress(bytes, source.ScopeId)
            : new IPAddress(bytes);
    }
}
