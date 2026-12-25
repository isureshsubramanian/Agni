using System.Text.Json;

namespace Agni.Web;

internal sealed record LogEntry(DateTimeOffset Time, string Kind, Action<Utf8JsonWriter> WriteFields,
    SecurityEventKind? SecurityKind = null, long EventCount = 0);
