using System.Net;

namespace Agni.Web.Access;

internal sealed class WaitingShare
{
    internal const int MostOfOneNetwork = 100;

    private readonly VisitorHolds _holds = new();

    internal bool Take(IPAddress? network)
    {
        if (network is null)
        {
            return true;
        }

        string name = VisitorAddress.Network48(network);
        if (_holds.Take(name, MostOfOneNetwork))
        {
            return true;
        }

        _holds.Release(name);
        return false;
    }

    internal void Release(IPAddress? network)
    {
        if (network is not null)
        {
            _holds.Release(VisitorAddress.Network48(network));
        }
    }
}
