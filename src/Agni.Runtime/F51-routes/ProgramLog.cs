namespace Agni.Runtime;

public static class ProgramLog
{
    private static readonly AsyncLocal<ProgramLogRequest?> s_request = new();

    public static void Enter(string requestNumber, string route, Action<ProgramLogLine>? sink)
    {
        ArgumentNullException.ThrowIfNull(requestNumber);
        ArgumentNullException.ThrowIfNull(route);
        s_request.Value = new ProgramLogRequest(requestNumber, route, sink);
    }

    public static void Write(string message, string[] pairs)
    {
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(pairs);
        ProgramLogRequest? request = s_request.Value;
        ProgramLogLine line = ProgramLogLine.Of(message, pairs, request?.Number, request?.Route);
        if (request?.Sink is { } sink)
        {
            sink(line);
            return;
        }

        Console.Error.WriteLine(line.ToJson(DateTimeOffset.UtcNow));
    }
}
