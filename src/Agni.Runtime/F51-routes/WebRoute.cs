namespace Agni.Runtime;

public sealed record WebRoute(
    int Number,
    string Method,
    IReadOnlyList<WebPiece> Pieces,
    IReadOnlyList<WebInput> Inputs,
    IReadOnlyList<WebAccess> Access,
    bool NeedsFresh,
    bool NeedsDevice,
    WebLimits Limits,
    string Function,
    SourceLocation Place)
{
    public IReadOnlyList<string> QueryNames => [.. Inputs.Where(static input => input.Source == WebInputSource.Query).Select(static input => input.Key)];

    public IReadOnlyList<string> HeaderNames => [.. Inputs.Where(static input => input.Source == WebInputSource.Header).Select(static input => input.Key)];

    public WebInputSource? Body => Inputs.FirstOrDefault(static input => input.Source is WebInputSource.Json or WebInputSource.Form)?.Source;

    public string Address => Pieces.Count == 0 ? "/" : string.Concat(Pieces.Select(static piece => piece.IsValue ? "/{" + piece.Text + "}" : "/" + piece.Text));
}
