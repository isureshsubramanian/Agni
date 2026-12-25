namespace Agni.Web.Access;

internal sealed record SessionEntry(string Account, Guid AccountId, DateTimeOffset Started, DateTimeOffset Used);
