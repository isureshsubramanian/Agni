using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private readonly LiftedFunctions _lifted;
    private string _owner = "fn";
    private IReadOnlyList<CoreType> _typeParameters = [];

    private void LowerForEach(SyntaxNode statement, LocalSymbol? symbol, SyntaxNode source, List<CoreStatement> into)
    {
        CoreType sourceType = TypeOf(source);
        if (sourceType.Kind == CoreTypeKind.Seq)
        {
            LowerSequenceLoop(statement, symbol, source, into);
            return;
        }

        TextSpan at = source.Span;
        CoreExpression items;
        CoreLocal? map = null;
        SyntaxNode place = Unwrap(source);
        if (sourceType.Kind == CoreTypeKind.List && place.Kind == SyntaxKind.NameExpression
            && _file.SymbolOf(place) is LocalSymbol or ParameterSymbol && !_file.SnapshotLoops.Contains(statement))
        {
            items = new CoreRead(LocalOf(place), at);
        }
        else
        {
            CoreExpression value = LowerValue(source, into);
            if (sourceType.Kind == CoreTypeKind.Map)
            {
                map = Temporary(sourceType, at);
                into.Add(Set(map, value, at));
                value = new CorePrimitive(CoreOperation.MapKeys, [new CoreRead(map, at)], CoreType.ListOf(sourceType.Arguments[0]), at);
            }

            CoreType listType = sourceType.Kind == CoreTypeKind.Map ? value.Type : sourceType.Kind == CoreTypeKind.Set ? CoreType.ListOf(sourceType.Arguments[0]) : sourceType;
            if (sourceType.Kind == CoreTypeKind.Set)
            {
                value = new CorePrimitive(CoreOperation.SetItems, [value], listType, at);
            }

            CoreLocal kept = Temporary(listType, at);
            into.Add(Set(kept, value, at));
            items = new CoreRead(kept, at);
        }

        CoreType item = items.Type.Arguments[0];
        CoreLocal index = Temporary(CoreType.IntType, at);
        into.Add(Set(index, new CoreConstant(CoreType.IntType, 0L, at), at));
        CoreLocal count = Temporary(CoreType.IntType, at);
        into.Add(Set(count, new CorePrimitive(CoreOperation.ListLength, [items], CoreType.IntType, at), at));
        int id = _nextLoop++;
        CoreLocal? value2 = symbol is null ? null : Declare(symbol, CoreLocalKind.LoopValue);
        var body = new List<CoreStatement>();
        if (value2 is not null)
        {
            body.Add(Set(value2, new CorePrimitive(CoreOperation.ListGet, [items, new CoreRead(index, at)], item, at), value2.Span));
        }

        if (map is not null && new ForSyntax(statement).Pair is { } pair && _file.SymbolOf(pair) is LocalSymbol second)
        {
            CoreLocal local = Declare(second, CoreLocalKind.LoopValue);
            body.Add(Set(local, new CorePrimitive(CoreOperation.MapValue,
                [new CoreRead(map, at), new CorePrimitive(CoreOperation.ListGet, [items, new CoreRead(index, at)], item, at)], local.Type, at), at));
        }

        _loops.Push(id);
        LowerStatements(Block(statement), body);
        _loops.Pop();
        var condition = new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(count, at)], CoreType.Bool, at);
        var step = new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at) { IsLoopIncrement = true };
        List<CoreLoopPromise> promises = LowerLoopPromises(statement, null, null);
        into.Add(new CoreLoop(id, InvariantChecks(promises), condition, body, [Set(index, step, at)], statement.Span)
        {
            Promises = promises,
            Counter = new CoreLoopCounter(index, count),
        });
    }

    private CoreFunctionValue NamedFunctionValue(SyntaxNode expression, FunctionSymbol function) =>
        new(Names.Function(function), null, TypeOf(expression), expression.Span)
        {
            TypeArguments = [.. _file.TypeArgumentsOf(expression).Select(Names.TypeOf)],
        };

    private CorePrimitive LowerValueCall(SyntaxNode call, FunctionSymbol function, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        var parts = new List<Lowered> { LowerPart(syntax.Callee) };
        parts.AddRange(syntax.Arguments.Select(a => LowerPart(a.Value)));
        List<CoreExpression> values = Combine(parts, into);
        CoreType result = Names.TypeOf(function.ReturnType);
        if (!EntryChecks.HoldsRange(function.ReturnType))
        {
            return new CorePrimitive(CoreOperation.CallValue, values, result, call.Span);
        }

        CoreLocal given = Temporary(result, call.Span);
        return new CorePrimitive(CoreOperation.CallValue, values, result, call.Span)
        {
            ResultCheck = new CoreResultCheck(given, EntryFor([(function.ReturnType, given, call.Span)])),
        };
    }

    private CoreFunctionValue LowerInline(SyntaxNode node, List<CoreStatement> into)
    {
        FunctionSymbol function = _file.SymbolOf(node) as FunctionSymbol ?? throw Unexpected(node, "has no inline function");
        IReadOnlyList<Symbol> captured = _file.CapturesOf(node);
        string name = _lifted.NextName(_owner);
        var child = new FunctionLowerer(_file, _lifted) { _owner = _owner, _typeParameters = _typeParameters };
        _lifted.Functions.Add(child.LowerInlineBody(node, function, captured, name));
        CoreExpression? captures = null;
        if (captured.Count > 0)
        {
            var reads = new List<CoreExpression>();
            foreach (Symbol symbol in captured)
            {
                reads.Add(_bySymbol.TryGetValue(symbol, out CoreLocal? local)
                    ? new CoreRead(local, node.Span)
                    : throw Unexpected(node, $"captures '{symbol.Name}', which has no local"));
            }

            captures = new CorePrimitive(CoreOperation.CaptureMake, reads, CoreType.Captures, node.Span);
        }

        return new CoreFunctionValue(name, captures, TypeOf(node), node.Span) { TypeArguments = _typeParameters };
    }

    private CoreFunction LowerInlineBody(SyntaxNode node, FunctionSymbol function, IReadOnlyList<Symbol> captured, string name)
    {
        var parameters = new List<CoreLocal>();
        CoreLocal? captures = null;
        if (captured.Count > 0)
        {
            captures = new CoreLocal(_locals.Count, "$captures", CoreType.Captures, CoreLocalKind.Parameter, node.Span);
            _locals.Add(captures);
            parameters.Add(captures);
        }

        foreach (ParameterSymbol parameter in function.Parameters)
        {
            parameters.Add(Declare(parameter, CoreLocalKind.Parameter));
        }

        var statements = new List<CoreStatement>();
        for (int i = 0; i < captured.Count; i++)
        {
            CoreLocal local = Declare(captured[i], CoreLocalKind.Let);
            var read = new CorePrimitive(
                CoreOperation.CaptureGet,
                [new CoreRead(captures!, node.Span), new CoreConstant(CoreType.IntType, (long)i, node.Span)],
                local.Type,
                node.Span);
            statements.Add(Set(local, read, node.Span));
        }

        CoreType returnType = Names.TypeOf(function.ReturnType);
        SyntaxNode body = Block(node);
        if (returnType == CoreType.Nothing)
        {
            statements.AddRange(LowerBody(body, returnType));
        }
        else
        {
            _returnType = returnType;
            ValueBlock block = LowerValueBlock(body);
            statements.AddRange(block.Statements);
            if (block.Value is not null)
            {
                statements.Add(new CoreJump(CoreJumpKind.Return, null, block.Value, block.ValueSpan ?? body.Span));
            }
        }

        return new CoreFunction(name, CoreFunctionKind.Function, false, parameters, returnType, [.. _locals], statements, node.Span, node.FirstToken.Span)
        {
            TypeParameters = _typeParameters,
        };
    }
}
