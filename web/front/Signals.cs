namespace Agni.Observability;

internal static class Signals
{
    public const string Name = "Agni.Web";
    public const string Events = "Agni-Web";

    public static readonly OperationMeasurements? Request = LocalOperation.For("web.request");
}
