namespace Agni.Semantics;

public sealed record ThroughTable(string Table, string Column, string Parent, string ParentColumn) : OwnerRule(Table);
