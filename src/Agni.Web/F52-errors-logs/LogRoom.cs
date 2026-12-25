namespace Agni.Web;

internal sealed class LogRoom(int lineCapacity, int windowCapacity)
{
    public Queue<LogEntry> Lines { get; } = new();

    public Dictionary<SecurityEventKey, SecurityWindow> Windows { get; } = new();

    public bool HasLineRoom => Lines.Count < lineCapacity;

    public bool HasRoomForEndedWindow => Lines.Count < lineCapacity - (lineCapacity / 2);

    public bool HasWindowRoom => Windows.Count < windowCapacity;
}
