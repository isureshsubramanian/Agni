using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private List<CoreLoopPromise> LowerLoopPromises(SyntaxNode loop, Symbol? loopValue, CoreLocal? counter)
    {
        var promises = new List<CoreLoopPromise>();
        foreach (LoopPromiseSyntax promise in LoopPromiseSyntax.Of(loop))
        {
            if (promise.Condition is not null)
            {
                promises.Add(LowerLoopPromise(promise, loopValue, counter));
            }
        }

        return promises;
    }

    private List<CoreStatement> InvariantChecks(IReadOnlyList<CoreLoopPromise> promises) =>
        [.. promises.Where(static p => p.IsInvariant).Select(p => new CoreCheck(
            CoreCheckKind.Invariant,
            new CoreCall(p.Helper, p.Arguments, CoreType.Bool, p.Span) { TypeArguments = _typeParameters },
            p.Text,
            p.Span)
        {
            Promiser = _owner,
        })];

    private CoreLoopPromise LowerLoopPromise(LoopPromiseSyntax promise, Symbol? loopValue, CoreLocal? counter)
    {
        SyntaxNode condition = promise.Condition!;
        var symbols = new List<Symbol>();
        foreach (SyntaxNode node in condition.DescendantNodesAndSelf().Where(static n => n.Kind == SyntaxKind.NameExpression))
        {
            if (_file.SymbolOf(node) is { } symbol and (LocalSymbol or ParameterSymbol)
                && (_bySymbol.ContainsKey(symbol) || ReferenceEquals(symbol, loopValue))
                && !symbols.Contains(symbol))
            {
                symbols.Add(symbol);
            }
        }

        string name = _lifted.NextPromiseName(_owner, promise.IsInvariant ? "invariant" : "decreases");
        var child = new FunctionLowerer(_file, _lifted) { _owner = _owner, _typeParameters = _typeParameters };
        var arguments = new List<CoreExpression>();
        TextSpan at = promise.Node.Span;
        if (_receiver is not null)
        {
            arguments.Add(new CoreRead(_receiver, at));
        }

        foreach (Symbol symbol in symbols)
        {
            arguments.Add(ReferenceEquals(symbol, loopValue) && counter is not null
                ? new CoreRead(counter, at)
                : new CoreRead(_bySymbol[symbol], at));
        }

        _lifted.Functions.Add(child.LowerPromiseBody(name, promise, symbols, _receiver?.Type));
        return new CoreLoopPromise(promise.IsInvariant, name, arguments, LoopPromiseText(promise), at);
    }

    private string LoopPromiseText(LoopPromiseSyntax promise) =>
        _file.Tree.TextOf(promise.Keyword) + " " + Formatter.OneLine(_file.Tree, promise.Condition!);

    private CoreFunction LowerPromiseBody(string name, LoopPromiseSyntax promise, IReadOnlyList<Symbol> symbols, CoreType? receiverType)
    {
        var parameters = new List<CoreLocal>();
        if (receiverType is not null)
        {
            var receiver = new CoreLocal(_locals.Count, "$self", receiverType, CoreLocalKind.Parameter, promise.Node.Span);
            _locals.Add(receiver);
            _receiver = receiver;
            parameters.Add(receiver);
        }

        foreach (Symbol symbol in symbols)
        {
            parameters.Add(Declare(symbol, CoreLocalKind.Parameter));
        }

        CoreType returnType = promise.IsInvariant ? CoreType.Bool : CoreType.IntType;
        _returnType = returnType;
        var body = new List<CoreStatement>();
        CoreExpression value = LowerValue(promise.Condition!, body);
        if (value.Type == CoreType.Byte)
        {
            value = new CorePrimitive(CoreOperation.ByteToInt, [value], CoreType.IntType, value.Span);
        }

        body.Add(new CoreJump(CoreJumpKind.Return, null, value, promise.Condition!.Span));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, parameters, returnType, [.. _locals], body, promise.Node.Span, promise.Keyword.Span)
        {
            TypeParameters = _typeParameters,
            IsPromise = true,
        };
    }

    private CoreLoopPromise? LowerFunctionDecreases(SyntaxNode declaration, FunctionSymbol function)
    {
        if (LoopPromiseSyntax.Of(declaration).FirstOrDefault(static p => p.Condition is not null) is not { Node: not null } promise
            || promise.Condition is null)
        {
            return null;
        }

        string name = _lifted.NextPromiseName(_owner, "decreases");
        var child = new FunctionLowerer(_file, _lifted) { _owner = _owner, _typeParameters = _receiver is null ? _typeParameters : _ownTypeArguments };
        _lifted.Functions.Add(child.LowerPromiseBody(name, promise, [.. function.Parameters], _receiver?.Type));
        return new CoreLoopPromise(false, name, [], LoopPromiseText(promise), promise.Node.Span);
    }

    private CoreRead LowerQuantifier(SyntaxNode expression, List<CoreStatement> into)
    {
        var quantifier = new QuantifierSyntax(expression);
        LocalSymbol symbol = _file.SymbolOf(expression) as LocalSymbol ?? throw Unexpected(expression, "has no value name");
        SyntaxNode source = quantifier.Source ?? throw Unexpected(expression, "has no source");
        SyntaxNode body = quantifier.Body ?? throw Unexpected(expression, "has no condition");
        TextSpan at = expression.Span;
        SyntaxNode range = Unwrap(source);
        CoreLocal? items = null;
        CoreLocal index = Temporary(CoreType.IntType, at);
        CoreLocal end = Temporary(CoreType.IntType, at);
        if (range.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(range).Operator.Kind == TokenKind.DotDot)
        {
            var ends = new BinarySyntax(range);
            List<CoreExpression> bounds = Combine([LowerPart(ends.Left), LowerPart(ends.Right)], into);
            into.Add(Set(index, bounds[0], at));
            into.Add(Set(end, bounds[1], at));
        }
        else
        {
            CoreExpression value = LowerValue(source, into);
            CoreType listType = value.Type.Kind == CoreTypeKind.Set ? CoreType.ListOf(value.Type.Arguments[0]) : value.Type;
            if (value.Type.Kind == CoreTypeKind.Set)
            {
                value = new CorePrimitive(CoreOperation.SetItems, [value], listType, at);
            }

            items = Temporary(listType, at);
            into.Add(Set(items, value, at) with { NoShare = true });
            into.Add(Set(index, new CoreConstant(CoreType.IntType, 0L, at), at));
            into.Add(Set(end, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(items, at)], CoreType.IntType, at), at));
        }

        CoreLocal result = Temporary(CoreType.Bool, at);
        into.Add(Set(result, new CoreConstant(CoreType.Bool, quantifier.IsForall, at), at));
        CoreLocal item = Declare(symbol, CoreLocalKind.LoopValue);
        var statements = new List<CoreStatement>
        {
            Set(
                item,
                items is null
                    ? new CoreRead(index, at)
                    : new CorePrimitive(CoreOperation.ListGet, [new CoreRead(items, at), new CoreRead(index, at)], item.Type, at),
                at),
        };
        Lowered condition = LowerPart(body);
        statements.AddRange(condition.Prelude);
        statements.Add(Set(result, condition.Value, body.Span));
        CoreExpression going = quantifier.IsForall
            ? new CoreRead(result, at)
            : new CorePrimitive(CoreOperation.Not, [new CoreRead(result, at)], CoreType.Bool, at);
        var test = new CoreChoose(
            new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(end, at)], CoreType.Bool, at),
            going,
            new CoreConstant(CoreType.Bool, false, at),
            at);
        var step = new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at) { IsLoopIncrement = true };
        into.Add(new CoreLoop(_nextLoop++, [], test, statements, [Set(index, step, at)], at)
        {
            Quantifier = new CoreQuantifierLoop(quantifier.IsForall, result, item, items, index, end, condition.Prelude, condition.Value),
        });
        return new CoreRead(result, at);
    }
}
