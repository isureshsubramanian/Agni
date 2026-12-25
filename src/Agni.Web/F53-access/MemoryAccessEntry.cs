namespace Agni.Web.Access;

internal sealed record MemoryAccessEntry(object Value, DateTimeOffset? Expires, CancellationTokenSource? Removal);
