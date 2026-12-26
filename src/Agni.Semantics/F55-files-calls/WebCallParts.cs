using Agni.Syntax;

namespace Agni.Semantics;

public sealed class WebCallParts
{
    internal Dictionary<SyntaxNode, WebAddressShape> AddressShapes { get; } = new(ReferenceEqualityComparer.Instance);

    internal Dictionary<SyntaxNode, WebCallUse> CallUses { get; } = new(ReferenceEqualityComparer.Instance);

    internal HashSet<SyntaxNode> Written { get; } = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, WebAddressShape> Addresses => AddressShapes;

    public IReadOnlyDictionary<SyntaxNode, WebCallUse> Calls => CallUses;

    public FileRouteParts Files { get; } = new();

    public WebTestParts Tests { get; } = new();

    public bool IsWritten(SyntaxNode node) => Written.Contains(node);

    internal IEnumerable<AgniType> TypesInUse(IReadOnlyCollection<AgniType> known)
    {
        if (CallUses.Count == 0)
        {
            return [.. Files.TypesInUse(known), .. Tests.TypesInUse(known)];
        }

        var types = new List<AgniType> { BuiltInTypes.CallError, BuiltInTypes.JsonError, BuiltInTypes.JsonProblem };
        var reads = new List<JsonCall>();
        foreach (WebCallUse use in CallUses.Values)
        {
            types.Add(BuiltInTypes.ResultOf(use.Answer, BuiltInTypes.CallError));
            if (use.Answer.Kind != TypeKind.Nothing)
            {
                types.Add(BuiltInTypes.ResultOf(use.Answer, BuiltInTypes.JsonError));
                reads.Add(new JsonCall(use.Answer, use.Address, null, null, Reads: true));
            }

            if (use.BodyType is { } body)
            {
                types.Add(BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError));
                reads.Add(new JsonCall(body, use.Address, null, null, Reads: false));
            }
        }

        return [.. types, .. JsonTypes.MadeWhileReading(reads, known), .. Files.TypesInUse(known), .. Tests.TypesInUse(known)];
    }
}
