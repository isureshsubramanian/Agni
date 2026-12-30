namespace Agni.Observability;

internal static class Signals
{
    public const string Name = "Agni.Runtime";
    public const string Events = "Agni-Runtime";

    public static readonly OperationMeasurements? ConsoleWrite = LocalOperation.For("console.write");
    public static readonly OperationMeasurements? BackgroundWork = LocalOperation.For("background.work");
}
