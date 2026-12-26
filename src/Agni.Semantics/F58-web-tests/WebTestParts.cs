using Agni.Syntax;

namespace Agni.Semantics;

public sealed class WebTestParts
{
    internal Dictionary<SyntaxNode, WebTestUse> CallUses { get; } = new(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, WebTestUse> Calls => CallUses;

    internal IEnumerable<AgniType> TypesInUse(IReadOnlyCollection<AgniType> known)
    {
        if (CallUses.Count == 0)
        {
            return [];
        }

        var types = new List<AgniType>
        {
            BuiltInTypes.TestServer, BuiltInTypes.TestVisitor, BuiltInTypes.TestAnswer, BuiltInTypes.OptionOf(AgniType.Text),
            BuiltInTypes.JsonError, BuiltInTypes.JsonProblem,
        };
        var reads = new List<JsonCall>();
        foreach ((SyntaxNode call, WebTestUse use) in CallUses)
        {
            AgniType? read = ReferenceEquals(use.Function, WebTestFunctions.Problem) ? BuiltInTypes.TestProblem : use.Answer;
            if (read is not null)
            {
                types.AddRange([read, BuiltInTypes.ResultOf(read, BuiltInTypes.JsonError)]);
                reads.Add(new JsonCall(read, call, null, null, Reads: true));
            }

            if (use.BodyType is { } body)
            {
                types.Add(BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError));
                reads.Add(new JsonCall(body, call, null, null, Reads: false));
            }
        }

        return [.. types, .. JsonTypes.MadeWhileReading(reads, known)];
    }
}
