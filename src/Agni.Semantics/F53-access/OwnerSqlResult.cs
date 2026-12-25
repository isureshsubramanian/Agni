namespace Agni.Semantics;

public sealed record OwnerSqlResult(string? Sql, IReadOnlyList<OwnerSqlValue> Values, IReadOnlyList<Agni.Diagnostics.Diagnostic> Diagnostics);
