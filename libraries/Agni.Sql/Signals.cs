namespace Agni.Observability;

internal static class Signals
{
    public const string Name = "Agni.Sql";
    public const string Events = "Agni-Sql";

    public static readonly OperationMeasurements? DatabaseWork = LocalOperation.For("database.operation");
}
