namespace Agni.Web.Access;

internal sealed record MemoryRow<T>(T Value, DateTimeOffset Expires);
