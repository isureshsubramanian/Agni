namespace Agni.Semantics;

public sealed record OwnerSqlValue(string Marker, OwnerSqlValueKind Kind, int? ArgumentNumber, string? Type);
