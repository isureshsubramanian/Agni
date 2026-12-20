using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private void LowerYield(SyntaxNode statement, List<CoreStatement> into)
    {
        CoreExpression value = LowerValue(Expression(statement), into);
        into.Add(new CoreYield(value, statement.Span));
    }

    private void LowerSequenceLoop(SyntaxNode statement, LocalSymbol? symbol, SyntaxNode source, List<CoreStatement> into)
    {
        CoreExpression sequence = LowerValue(source, into);
        int id = _nextLoop++;
        CoreLocal? item = symbol is null ? null : Declare(symbol, CoreLocalKind.LoopValue);
        List<CoreLoopPromise> promises = LowerLoopPromises(statement, null, null);

        _loops.Push(id);
        List<CoreStatement> body = LowerBlock(Block(statement));
        _loops.Pop();

        into.Add(new CoreSequenceLoop(id, sequence, item, InvariantChecks(promises), body, statement.Span)
        {
            Promises = promises,
        });
    }

    private List<CoreStatement> LowerSequenceEntryChecks(FunctionSymbol function, string owner, IReadOnlyList<CoreLocal> parameters)
    {
        var checks = new List<CoreStatement>();
        CheckRequires(function, owner, [.. parameters.Select(p => new CoreRead(p, function.NameSpan))],
            function.NameSpan, checks, _ownTypeArguments);
        return checks;
    }
}
