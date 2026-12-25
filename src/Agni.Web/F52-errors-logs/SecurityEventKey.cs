namespace Agni.Web;

internal readonly record struct SecurityEventKey(SecurityEventKind Kind, string Route, string VisitorKey, bool HasDigest);
