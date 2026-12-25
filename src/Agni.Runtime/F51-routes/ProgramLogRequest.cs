namespace Agni.Runtime;

internal sealed record ProgramLogRequest(string Number, string Route, Action<ProgramLogLine>? Sink);
