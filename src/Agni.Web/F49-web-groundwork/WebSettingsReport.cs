namespace Agni.Web;

public sealed class WebSettingsReport
{
    internal WebSettingsReport(WebServerSettings? settings, IReadOnlyList<string> problems)
    {
        Settings = settings;
        Problems = problems;
    }

    public WebServerSettings? Settings { get; }

    public IReadOnlyList<string> Problems { get; }

    public bool IsGood => Problems.Count == 0;

    public override string ToString() => string.Join('\n', Problems);
}
