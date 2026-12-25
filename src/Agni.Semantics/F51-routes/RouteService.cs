namespace Agni.Semantics;

public sealed record RouteService(string Name, Func<AgniType, bool> Fits);
