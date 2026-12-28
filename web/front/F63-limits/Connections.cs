namespace AgniWeb.Front;

internal sealed class Connections(int mostForNetwork)
{
    private readonly Lock gate = new();
    private readonly Dictionary<Visitor, (int Open, int Unfinished)> networks = [];

    public int MostUnfinished { get; } = Math.Max(1, mostForNetwork / 4);

    public int Open
    {
        get
        {
            lock (gate)
            {
                return networks.Values.Sum(static network => network.Open);
            }
        }
    }

    public ConnectionPlace? Take(Visitor network, out string limit)
    {
        lock (gate)
        {
            (int open, int unfinished) = networks.GetValueOrDefault(network);
            limit = open >= mostForNetwork ? "connections for each network"
                : unfinished >= MostUnfinished ? "unfinished connections for each network"
                : "";
            if (limit.Length > 0)
            {
                return null;
            }

            networks[network] = (open + 1, unfinished + 1);
            return new ConnectionPlace(this, network);
        }
    }

    public void Change(Visitor network, int open, int unfinished)
    {
        lock (gate)
        {
            (int openBefore, int unfinishedBefore) = networks.GetValueOrDefault(network);
            networks[network] = (openBefore + open, unfinishedBefore + unfinished);
            if (openBefore + open <= 0)
            {
                networks.Remove(network);
            }
        }
    }
}

internal sealed class ConnectionPlace(Connections connections, Visitor network) : IDisposable
{
    private int arrived;
    private int given;

    public bool HasArrived => Volatile.Read(ref arrived) != 0;

    public void Arrive()
    {
        if (Interlocked.Exchange(ref arrived, 1) == 0)
        {
            connections.Change(network, 0, -1);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref given, 1) == 0)
        {
            Arrive();
            connections.Change(network, -1, 0);
        }
    }
}
