using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private void CheckFunctionDecreases(BodyContext context)
    {
        int count = 0;
        foreach (LoopPromiseSyntax promise in LoopPromiseSyntax.Of(context.Declaration))
        {
            if (promise.Condition is not { } measure)
            {
                continue;
            }

            if (++count > 1)
            {
                Report(DiagnosticCodes.DecreasesTwice, promise.Keyword.Span, "This function already has a 'decreases' line; a function has at most one.");
                continue;
            }

            CheckLoopPromise(promise, measure, context.Name, context.ReturnType);
        }
    }

    private void CheckLoopPromises(SyntaxNode loop, LocalSymbol? rangeValue, string? itemName, bool overSequence = false)
    {
        if (_body is null)
        {
            return;
        }

        bool isFor = loop.Kind == SyntaxKind.ForStatement;
        int decreases = 0;
        foreach (LoopPromiseSyntax promise in LoopPromiseSyntax.Of(loop))
        {
            if (promise.Condition is not { } condition)
            {
                continue;
            }

            if (!promise.IsInvariant)
            {
                if (overSequence)
                {
                    ReportSequence(
                        DiagnosticCodes.SequenceLoopDecreases, promise.Keyword.Span,
                        "A 'for' loop over a sequence cannot have a 'decreases' line. Remove the line.",
                        "Remove the 'decreases' line", promise.Node.Span, string.Empty);
                    continue;
                }

                if (isFor)
                {
                    Report(DiagnosticCodes.DecreasesOnFor, promise.Keyword.Span, "A 'for' loop always finishes, so it needs no 'decreases' line; remove it.");
                    continue;
                }

                if (++decreases > 1)
                {
                    Report(DiagnosticCodes.DecreasesTwice, promise.Keyword.Span, "This loop already has a 'decreases' line; a loop has at most one.");
                    continue;
                }
            }

            if (itemName is not null && Mentions(condition, itemName) is { } use)
            {
                Report(
                    DiagnosticCodes.LoopValueInInvariant,
                    use.Span,
                    $"'{itemName}' has no value before the loop takes its first item, so the 'invariant' cannot use it. Loop over the positions instead ('for i in 0..items.length') if the invariant needs to say how far the loop has gone.");
                continue;
            }

            Scope outer = _scope;
            _scope = new Scope(ScopeKind.Block, outer);
            if (rangeValue is not null)
            {
                DeclareLocal(rangeValue);
            }

            try
            {
                CheckLoopPromise(promise, condition, _body.Name, _body.ReturnType);
            }
            finally
            {
                _scope = outer;
            }
        }
    }

    private SyntaxNode? Mentions(SyntaxNode condition, string name) =>
        condition.DescendantNodesAndSelf().FirstOrDefault(n => n.Kind == SyntaxKind.NameExpression
            && n.ChildTokens().FirstOrDefault() is { Kind: TokenKind.Name } token
            && string.Equals(TextOf(token), name, StringComparison.Ordinal));

    private void CheckLoopPromise(LoopPromiseSyntax promise, SyntaxNode condition, string function, AgniType returnType)
    {
        string word = TextOf(promise.Keyword);
        _promise = new PromiseContext(IsEnsures: false, function, returnType) { Keyword = word };
        try
        {
            if (promise.IsInvariant)
            {
                CheckCondition(condition, word);
                return;
            }

            AgniType type = CheckValue(condition);
            if (!type.IsError && type.Plain != AgniType.IntType && type.Plain != AgniType.Byte)
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    condition.Span,
                    $"A 'decreases' line names a whole number (Int) that gets smaller each time; this is {type}.");
            }
        }
        finally
        {
            _promise = null;
            _insideOld = false;
        }
    }

    private AgniType CheckQuantifier(SyntaxNode expression)
    {
        var quantifier = new QuantifierSyntax(expression);
        string word = TextOf(quantifier.Keyword);
        AgniType item = AgniType.Error;
        if (quantifier.Source is { } source)
        {
            SyntaxNode range = TreeReader.Unwrap(source);
            if (range.Kind == SyntaxKind.BinaryExpression && TreeReader.OperatorToken(range) is { Kind: TokenKind.DotDot })
            {
                foreach (SyntaxNode end in TreeReader.Expressions(range))
                {
                    ExpectType(AgniType.IntType, CheckValue(end), end, "The ends of a range are Int");
                }

                _types[range] = AgniType.Error;
                item = AgniType.IntType;
            }
            else
            {
                AgniType sourceType = CheckValue(source);
                if (sourceType.Kind == TypeKind.Seq)
                {
                    ReportSequence(
                        DiagnosticCodes.SequenceQuantifier, source.Span,
                        $"'{word}' cannot go through a sequence. For a finite sequence, make a list with '.to_list()' first.",
                        "Use a list of the items", source.Span, SequenceAsList(source));
                    return AgniType.Error;
                }

                item = QuantifierItemType(source, sourceType, word);
            }
        }

        if (_promise is null)
        {
            Report(
                DiagnosticCodes.QuantifierOutsidePromise,
                quantifier.Keyword.Span,
                $"'{word}' is written only in a promise ('requires', 'ensures' or a loop's 'invariant'). In the body, go through the items with a 'for' loop.");
        }

        Scope outer = _scope;
        _scope = new Scope(ScopeKind.Block, outer);
        try
        {
            SyntaxToken name = quantifier.Name;
            if (!name.IsMissing)
            {
                var value = new LocalSymbol(TextOf(name), SymbolKind.LoopValue, item, expression, name.Span);
                _symbols[expression] = value;
                DeclareLocal(value);
            }

            if (quantifier.Body is { } body)
            {
                CheckCondition(body, word);
            }
        }
        finally
        {
            _scope = outer;
        }

        return AgniType.Bool;
    }

    private AgniType QuantifierItemType(SyntaxNode source, AgniType sourceType, string word)
    {
        if (sourceType.IsError || ReportUnhandledOperand(source, sourceType, $"'{word}'"))
        {
            return AgniType.Error;
        }

        switch (sourceType.Kind)
        {
            case TypeKind.List:
            case TypeKind.Set:
                return sourceType.Element!;
            case TypeKind.Map:
                ReportNotYetSupported(source.Span, $"'{word}' over a map (how it names each key and value is not decided yet) is");
                return AgniType.Error;
            default:
                Report(
                    DiagnosticCodes.QuantifierSource,
                    source.Span,
                    $"'{word}' goes through a list, a set or a range 'a..b'; this is {WithArticle(sourceType)}.");
                return AgniType.Error;
        }
    }
}
