namespace Agni.Web;

internal sealed record RequestAddress(string[] Pieces, IReadOnlyList<KeyValuePair<string, string>> Query)
{
    public string Path => "/" + string.Join('/', Pieces);

    public string RawPath { get; init; } = "/";
}
