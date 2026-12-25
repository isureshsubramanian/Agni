namespace Agni.Semantics;

public sealed record OwnerForeignKey(string Table, IReadOnlyList<string> Columns, string Parent, IReadOnlyList<string> ParentColumns);
