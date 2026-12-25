using System.Text.Json;

namespace Agni.Web;

public sealed record RefusedSummaryLine(DateTimeOffset Time, string What, int Repeated)
{
    public string ToJson() => JsonSerializer.Serialize(new
    {
        time = Time.UtcDateTime,
        kind = "refused",
        what = What,
        repeated = Repeated,
    });
}
