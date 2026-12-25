namespace Agni.Semantics;

public sealed record WebQueryPair(string Name, IReadOnlyList<WebAddressPart> Value);
