namespace Agni.Web.Tests.Server;

internal sealed record RawAnswer(IReadOnlyList<int> Codes, bool Closed, string Text, long Milliseconds)
{
    public int Code => Codes.Count > 0 ? Codes[0] : 0;

    public string Body => Text.Contains("\r\n\r\n", StringComparison.Ordinal) ? Text[(Text.IndexOf("\r\n\r\n", StringComparison.Ordinal) + 4)..] : string.Empty;

    public override string ToString() => Code + " " + (Text.Length > 300 ? Text[..300] : Text);
}
