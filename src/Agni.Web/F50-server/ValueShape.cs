namespace Agni.Web;

public sealed record ValueShape(
    ValueKind Kind,
    long Min = long.MinValue,
    long Max = long.MaxValue,
    bool Optional = false,
    ValueShape? ListOf = null,
    IReadOnlyDictionary<string, ValueShape>? Record = null,
    IReadOnlyList<string>? Cases = null,
    bool Personal = false);
