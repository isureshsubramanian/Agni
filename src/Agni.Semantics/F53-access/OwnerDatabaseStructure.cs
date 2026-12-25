namespace Agni.Semantics;

public sealed record OwnerDatabaseStructure(IReadOnlyList<OwnerTable> Tables, IReadOnlyList<OwnerForeignKey> ForeignKeys, string? CompanyColumn = null);
