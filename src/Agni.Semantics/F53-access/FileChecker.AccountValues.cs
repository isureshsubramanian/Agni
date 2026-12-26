using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckAccountValuePlaces() => ReportMadeOutsideTests(AccountCodes.AccountValueMade, [.. AccountValuesMade()]);

    private void CheckAccountInputs(IEnumerable<RouteInput> inputs)
    {
        foreach (RouteInput input in inputs.Where(static input => input.Source is WebInputSource.Json or WebInputSource.Form && HoldsAccountValue(input.Parameter.Type)))
        {
            Report(AccountCodes.AccountValueMade, input.Parameter.NameSpan,
                $"The body would let the visitor write '{input.Parameter.Name}' ({input.Parameter.Type}). {AccountValueMaker(input.Parameter.Type)}");
        }
    }

    private IEnumerable<(SyntaxNode Node, TextSpan At, string Message)> AccountValuesMade()
    {
        foreach (SyntaxNode node in _tree.Root.DescendantNodesAndSelf())
        {
            if (node.Kind == SyntaxKind.CallExpression && _symbols.GetValueOrDefault(node) is CaseSymbol { Owner: { } owner } && HoldsAccountValue(owner.Type))
            {
                yield return (node, new CallSyntax(node).Callee.Span, AccountValueMaker(owner.Type));
            }
            else if (ReadType(node) is { } read && HoldsAccountValue(read))
            {
                yield return (node, new CallSyntax(node).Callee.Span, AccountValueMaker(read));
            }
            else if (ChangedPart(node) is { } changed && ChangedBuiltIn(changed, HoldsAccountValue) is { } type)
            {
                yield return (node, changed.Span, $"The fields of {type} are only read. Change them only in a 'test' block.");
            }
        }
    }

    private static string AccountValueMaker(AgniType type) =>
        AccountTypes.IsMessage(type)
            ? "An AccountMessage comes only from the login, to the function below 'on account_message'; the program never makes one. Make one only in a 'test' block."
            : "A User is the signed-in person, whom only the login knows; the program never makes one. Ask for 'user: User' in the route function, or make one only in a 'test' block.";

    private static bool HoldsAccountValue(AgniType type) =>
        AccountTypes.IsUser(type) || AccountTypes.IsMessage(type)
        || new[] { type.Element, type.Key, type.Failure }.OfType<AgniType>().Concat(type.Data?.Arguments ?? []).Any(HoldsAccountValue);
}
