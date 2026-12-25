namespace Agni.Semantics;

sealed record OwnerJoin(string JoinType, string Name, string Alias, OwnerQuery? Query, OwnerExpression? On);
