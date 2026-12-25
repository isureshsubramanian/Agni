namespace Agni.Web.Access;

internal sealed record AttemptWindow(int Tries, DateTimeOffset Until);
