namespace Agni.Semantics;

public sealed record WebAddressShape(
    string Site,
    string ListedSite,
    IReadOnlyList<IReadOnlyList<WebAddressPart>> Pieces,
    IReadOnlyList<WebQueryPair> Query)
{
    public IEnumerable<WebAddressPart> Parts => Pieces.SelectMany(static piece => piece).Concat(Query.SelectMany(static pair => pair.Value));
}
