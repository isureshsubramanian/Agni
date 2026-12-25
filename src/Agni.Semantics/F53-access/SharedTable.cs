namespace Agni.Semantics;

public sealed record SharedTable(string Table) : OwnerRule(Table);
