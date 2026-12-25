namespace Agni.Semantics;

public sealed record OwnedTable(string Table, string Column, IReadOnlyList<string> Read, IReadOnlyList<string> Change) : OwnerRule(Table);
