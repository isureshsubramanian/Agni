using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private int _nextHandle;

    private bool TryLowerParallel(SyntaxNode expression, SyntaxNode operand, List<CoreStatement> into, out CoreExpression result)
    {
        SyntaxNode target = Unwrap(operand);
        switch (target.Kind)
        {
            case SyntaxKind.ParallelExpression:
                result = LowerParallelBlock(target, null, into);
                return true;
            case SyntaxKind.ParallelForExpression:
                result = LowerParallelFor(expression, target, into);
                return true;
            default:
                result = CallAlreadyDone;
                return false;
        }
    }

    private bool TryLowerLetPattern(SyntaxNode statement, List<CoreStatement> into)
    {
        if (statement.ChildNode(SyntaxKind.LetPattern) is null)
        {
            return false;
        }

        SyntaxNode value = Unwrap(Expression(statement));
        if (value.Kind != SyntaxKind.UnaryExpression || new UnarySyntax(value).Operator.Kind != TokenKind.AwaitKeyword
            || Unwrap(new UnarySyntax(value).Operand) is not { Kind: SyntaxKind.ParallelExpression } block)
        {
            throw Unexpected(statement, "takes apart something other than 'await parallel { ... }'");
        }

        IReadOnlyList<Symbol?> names = _file.LetPatternSymbols.TryGetValue(statement, out IReadOnlyList<Symbol?>? found)
            ? found
            : throw Unexpected(statement, "has no names for its parts");
        LowerParallelBlock(block, names, into);
        return true;
    }

    private CoreConstant LowerParallelBlock(SyntaxNode block, IReadOnlyList<Symbol?>? names, List<CoreStatement> into)
    {
        SyntaxNode[] items = [.. new ParallelSyntax(block).Items];
        IReadOnlyList<AgniType> types = _file.ParallelItemTypes.TryGetValue(block, out IReadOnlyList<AgniType>? known)
            ? known
            : throw Unexpected(block, "has no item types");
        if (types.Count != items.Length || names is not null && names.Count != items.Length)
        {
            throw Unexpected(block, "has a different number of items, types or names");
        }

        var handles = new CoreLocal[items.Length];
        for (int i = 0; i < items.Length; i++)
        {
            CoreType result = Names.TypeOf(types[i]);
            CoreFunctionValue task = LiftTask(items[i], isBlock: false, result);
            CoreType started = CoreType.StartedOf(result);
            handles[i] = Handle(started, items[i].Span);
            into.Add(Set(handles[i], new CorePrimitive(CoreOperation.TaskStart, [task], started, items[i].Span), items[i].Span));
        }

        for (int i = 0; i < items.Length; i++)
        {
            var awaited = new CoreAwait(new CoreRead(handles[i], items[i].Span), items[i].Span);
            if (awaited.Type != CoreType.Nothing && names?[i] is { } name)
            {
                CoreLocal local = Declare(name, CoreLocalKind.Let);
                into.Add(Set(local, awaited, items[i].Span));
            }
            else
            {
                into.Add(new CoreDo(awaited, items[i].Span));
            }
        }

        return CallAlreadyDone;
    }

    private CoreExpression LowerParallelFor(SyntaxNode expression, SyntaxNode node, List<CoreStatement> into)
    {
        var syntax = new ParallelForSyntax(node);
        TextSpan at = node.Span;
        CoreType givenType = TypeOf(node);
        CoreType result = givenType.Kind == CoreTypeKind.List ? givenType.Arguments[0] : CoreType.Nothing;
        CoreRead items = LoopItems(syntax.Source, into);
        CoreType item = items.Type.Arguments[0];
        CoreType started = CoreType.StartedOf(result);
        CoreType handleList = CoreType.ListOf(started);

        CoreLocal handles = Temporary(handleList, at);
        into.Add(Set(handles, new CorePrimitive(CoreOperation.ListMake, [], handleList, at), at));
        CoreLocal index = Temporary(CoreType.IntType, at);
        into.Add(Set(index, new CoreConstant(CoreType.IntType, 0L, at), at));
        CoreLocal count = Temporary(CoreType.IntType, at);
        into.Add(Set(count, new CorePrimitive(CoreOperation.ListLength, [items], CoreType.IntType, at), at));
        CoreLocal value = _file.SymbolOf(node) is LocalSymbol symbol
            ? Declare(symbol, CoreLocalKind.LoopValue)
            : Temporary(item, syntax.Name.Span);
        var startBody = new List<CoreStatement>
        {
            Set(value, new CorePrimitive(CoreOperation.ListGet, [items, new CoreRead(index, at)], item, at), syntax.Name.Span),
        };
        CoreFunctionValue task = LiftTask(syntax.Body, isBlock: true, result);
        CoreLocal handle = Handle(started, syntax.Body.Span);
        startBody.Add(Set(handle, new CorePrimitive(CoreOperation.TaskStart, [task], started, syntax.Body.Span), syntax.Body.Span));
        startBody.Add(Set(handles, new CorePrimitive(CoreOperation.ListPush, [new CoreRead(handles, at), new CoreRead(handle, at)], handleList, at), at));
        into.Add(CountedLoop(index, count, startBody, syntax.Name.Span) with
        {
            Parallel = new CoreParallelLoop(items.Local, handles, null, null),
        });

        CoreLocal waitIndex = Temporary(CoreType.IntType, at);
        into.Add(Set(waitIndex, new CoreConstant(CoreType.IntType, 0L, at), at));
        CoreLocal waitCount = Temporary(CoreType.IntType, at);
        into.Add(Set(waitCount, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(handles, at)], CoreType.IntType, at), at));
        var next = new CorePrimitive(CoreOperation.ListGet, [new CoreRead(handles, at), new CoreRead(waitIndex, at)], started, at);
        var awaited = new CoreAwait(next, expression.Span);
        var waitBody = new List<CoreStatement>();
        if (result == CoreType.Nothing)
        {
            waitBody.Add(new CoreDo(awaited, expression.Span));
            into.Add(CountedLoop(waitIndex, waitCount, waitBody, syntax.Body.LastToken.Span));
            return CallAlreadyDone;
        }

        CoreLocal results = Temporary(givenType, at);
        into.Add(Set(results, new CorePrimitive(CoreOperation.ListMake, [], givenType, at), at));
        CoreLocal one = Temporary(result, at);
        waitBody.Add(Set(one, awaited, expression.Span));
        waitBody.Add(Set(results, new CorePrimitive(CoreOperation.ListPush, [new CoreRead(results, at), new CoreRead(one, at)], givenType, at), at));
        into.Add(CountedLoop(waitIndex, waitCount, waitBody, syntax.Body.LastToken.Span) with
        {
            Parallel = new CoreParallelLoop(items.Local, results, value, task),
        });
        return new CoreRead(results, at);
    }

    private CoreRead LoopItems(SyntaxNode source, List<CoreStatement> into)
    {
        CoreType sourceType = TypeOf(source);
        TextSpan at = source.Span;
        CoreExpression value = LowerValue(source, into);
        switch (sourceType.Kind)
        {
            case CoreTypeKind.List:
                break;
            case CoreTypeKind.Set:
                value = new CorePrimitive(CoreOperation.SetItems, [value], CoreType.ListOf(sourceType.Arguments[0]), at);
                break;
            case CoreTypeKind.Map:
                value = new CorePrimitive(CoreOperation.MapKeys, [value], CoreType.ListOf(sourceType.Arguments[0]), at);
                break;
            default:
                throw Unexpected(source, "is not a list or a set to go through");
        }

        CoreLocal kept = Temporary(value.Type, at);
        into.Add(Set(kept, value, at));
        return new CoreRead(kept, at);
    }

    private CoreLoop CountedLoop(CoreLocal index, CoreLocal count, List<CoreStatement> body, TextSpan at)
    {
        var condition = new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(count, at)], CoreType.Bool, at);
        var step = new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at) { IsLoopIncrement = true };
        return new CoreLoop(_nextLoop++, [], condition, body, [Set(index, step, at)], at)
        {
            Counter = new CoreLoopCounter(index, count),
        };
    }

    private CoreLocal Handle(CoreType type, TextSpan span)
    {
        _nextHandle++;
        var local = new CoreLocal(_locals.Count, "$h" + _nextHandle.ToString(CultureInfo.InvariantCulture), type, CoreLocalKind.Temporary, span);
        _locals.Add(local);
        return local;
    }

    private CoreFunctionValue LiftTask(SyntaxNode node, bool isBlock, CoreType result)
    {
        List<Symbol> captured = TaskCaptures(node);
        CoreLocal? receiver = _receiver is not null && node.DescendantNodesAndSelf().Any(ReadsReceiver)
            ? _receiver
            : null;
        string name = _lifted.NextName(_owner);
        var child = new FunctionLowerer(_file, _lifted) { _owner = _owner, _typeParameters = _typeParameters };
        _lifted.Functions.Add(child.LowerTaskBody(node, isBlock, captured, receiver, result, name));
        var reads = new List<CoreExpression>();
        foreach (Symbol symbol in captured)
        {
            reads.Add(SharedForTask(new CoreRead(_bySymbol[symbol], node.Span)));
        }

        if (receiver is not null)
        {
            reads.Add(SharedForTask(new CoreRead(receiver, node.Span)));
        }

        CoreExpression? captures = reads.Count > 0
            ? new CorePrimitive(CoreOperation.CaptureMake, reads, CoreType.Captures, node.Span)
            : null;
        return new CoreFunctionValue(name, captures, CoreType.FunctionOf([], result), node.Span) { TypeArguments = _typeParameters };
    }

    private bool ReadsReceiver(SyntaxNode node) =>
        (node.Kind == SyntaxKind.NameExpression && _file.SymbolOf(node) is FieldSymbol)
        || (node.Kind == SyntaxKind.CallExpression && new CallSyntax(node).Callee.Kind == SyntaxKind.NameExpression && MemberOf(_file.SymbolOf(node)) is not null);

    private static CoreExpression SharedForTask(CoreExpression value) =>
        MayHoldCollections(value.Type)
            ? new CorePrimitive(CoreOperation.DeepShare, [value], value.Type, value.Span)
            : value;

    private static bool MayHoldCollections(CoreType type) => type.Kind is not (CoreTypeKind.Nothing or CoreTypeKind.IntType
        or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text or CoreTypeKind.Byte
        or CoreTypeKind.Database);

    private List<Symbol> TaskCaptures(SyntaxNode node)
    {
        var found = new List<Symbol>();
        var seen = new HashSet<Symbol>(ReferenceEqualityComparer.Instance);
        foreach (SyntaxNode part in node.DescendantNodesAndSelf())
        {
            if (_file.SymbolOf(part) is { } symbol and (LocalSymbol or ParameterSymbol)
                && _bySymbol.ContainsKey(symbol) && seen.Add(symbol))
            {
                found.Add(symbol);
            }
        }

        return found;
    }

    private CoreFunction LowerTaskBody(SyntaxNode node, bool isBlock, List<Symbol> captured, CoreLocal? receiver, CoreType result, string name)
    {
        var parameters = new List<CoreLocal>();
        int captureCount = captured.Count + (receiver is null ? 0 : 1);
        CoreLocal? captures = null;
        if (captureCount > 0)
        {
            captures = new CoreLocal(_locals.Count, "$captures", CoreType.Captures, CoreLocalKind.Parameter, node.Span);
            _locals.Add(captures);
            parameters.Add(captures);
        }

        var statements = new List<CoreStatement>();
        for (int i = 0; i < captured.Count; i++)
        {
            CoreLocal local = Declare(captured[i], CoreLocalKind.Let);
            statements.Add(Set(local, CaptureAt(captures!, i, local.Type, node.Span), node.Span));
        }

        if (receiver is not null)
        {
            var self = new CoreLocal(_locals.Count, receiver.Name, receiver.Type, CoreLocalKind.Let, receiver.Span);
            _locals.Add(self);
            _receiver = self;
            statements.Add(Set(self, CaptureAt(captures!, captured.Count, self.Type, node.Span), node.Span));
        }

        _returnType = result;
        SyntaxNode? final = node;
        if (isBlock)
        {
            SyntaxNode[] lines = [.. new BlockSyntax(node).Statements];
            for (int i = 0; i < lines.Length - 1; i++)
            {
                LowerStatement(lines[i], statements);
            }

            final = lines.Length == 0 ? null : lines[^1];
            if (final is not null && final.Kind == SyntaxKind.ExpressionStatement && FirstExpression(final) is { } last)
            {
                final = last;
            }
            else if (final is not null)
            {
                LowerStatement(final, statements);
                final = null;
            }
        }

        bool waits = final is not null && IsAsyncCall(final);
        if (final is not null)
        {
            CoreExpression value = waits
                ? LowerAwait(final, final, statements)
                : result == CoreType.Nothing ? LowerTaskEffect(final, statements) : LowerValue(final, statements);
            if (result != CoreType.Nothing)
            {
                statements.Add(new CoreJump(CoreJumpKind.Return, null, value, final.Span));
            }
        }

        if (result == CoreType.Nothing)
        {
            statements.Add(new CoreJump(CoreJumpKind.Return, null, null, node.LastToken.Span));
        }

        return new CoreFunction(name, CoreFunctionKind.Function, false, parameters, result, [.. _locals], statements, node.Span, node.FirstToken.Span)
        {
            IsAsync = waits,
            IsParallelTask = true,
            MakesTestSecret = _makesTestSecret,
            TypeParameters = _typeParameters,
        };
    }

    private CoreConstant LowerTaskEffect(SyntaxNode expression, List<CoreStatement> into)
    {
        LowerEffect(expression, expression.Span, into);
        return CallAlreadyDone;
    }

    private static CorePrimitive CaptureAt(CoreLocal captures, int index, CoreType type, TextSpan span) =>
        new(CoreOperation.CaptureGet, [new CoreRead(captures, span), new CoreConstant(CoreType.IntType, (long)index, span)], type, span);

    private bool IsAsyncCall(SyntaxNode expression) =>
        Unwrap(expression) is { Kind: SyntaxKind.CallExpression } call
        && (_file.DatabaseCalls.TryGetValue(call, out DatabaseCall? database)
            ? database.Kind is not (DatabaseCallKind.ForUser or DatabaseCallKind.WithLimit)
            : _file.SymbolOf(call) is FunctionSymbol { IsAsync: true });
}
