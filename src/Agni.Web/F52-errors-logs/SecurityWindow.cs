namespace Agni.Web;

internal sealed record SecurityWindow(long Started, string Visitor)
{
    public DateTimeOffset FirstRepeat { get; set; }

    public long Repeats { get; set; }
}
