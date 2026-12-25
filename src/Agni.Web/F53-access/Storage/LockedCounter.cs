namespace Agni.Web.Access;

internal readonly record struct LockedCounter(bool Stored, AttemptWindow? Window);
