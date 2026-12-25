using System.Text.Json;

namespace Agni.Web;

public sealed record RequestLogLine(
    DateTimeOffset Time,
    string Kind,
    string? Route,
    int Status,
    double Milliseconds,
    string Number,
    string? User,
    string Reason,
    string Detail)
{
    public string ToJson() => JsonSerializer.Serialize(new
    {
        time = Time.UtcDateTime,
        kind = Kind,
        route = Route,
        status = Status,
        ms = Milliseconds,
        number = Number,
        user = User,
        reason = Reason,
        detail = Detail,
    });
}
