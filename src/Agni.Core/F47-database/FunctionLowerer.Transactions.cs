using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private OpenTransaction? _transaction;

    private IReadOnlyList<CoreStatement> PassOn(CoreExpression failure, bool staysInTransaction, TextSpan at)
    {
        var leaving = new CoreJump(CoreJumpKind.Return, null, failure, at);
        if (_transaction is not { } open)
        {
            return [leaving];
        }

        if (staysInTransaction)
        {
            return [Set(open.Result, failure, at), new CoreJump(CoreJumpKind.Break, open.Loop, null, at)];
        }

        return [UndoTransaction(open.Database, at), leaving];
    }

    private static CoreDo UndoTransaction(CoreLocal database, TextSpan at) =>
        new(DatabaseWait(CoreDatabaseAction.Undo, database, CoreType.DatabaseAnswer, at), at);

    private CoreRead LowerTransaction(SyntaxNode node, List<CoreStatement> into)
    {
        if (_transaction is not null)
        {
            throw Unexpected(node, "opens a transaction inside another transaction");
        }

        var syntax = new TransactionSyntax(node);
        TextSpan at = syntax.Keyword.Span;
        TextSpan end = syntax.Body.LastToken.Span;
        Symbol symbol = _file.SymbolOf(syntax.Database) ?? throw Unexpected(node, "names no database");
        CoreLocal outside = LocalOf(syntax.Database);
        CoreLocal result = Temporary(TypeOf(node), at);
        CoreRead opening = Hold(DatabaseWait(CoreDatabaseAction.Begin, outside, CoreType.DatabaseOpening, at), at, into);

        CoreLocal inside = Declare(symbol, CoreLocalKind.Let);
        var work = new List<CoreStatement>
        {
            Set(inside, new CoreDatabaseValue(CoreDatabasePart.Opened, [opening], CoreType.Database, at), at),
            Set(result, new CoreConstruct(result.Type, BuiltInTypes.Ok, [], at), at),
        };
        work.AddRange(RunOnce(syntax.Body, inside, result, at));
        _bySymbol[symbol] = outside;

        var save = new List<CoreStatement>();
        CoreRead saved = Hold(DatabaseWait(CoreDatabaseAction.Save, inside, CoreType.DatabaseAnswer, end), end, save);
        save.Add(new CoreIf(DatabaseFailed(saved, end), [Set(result, DatabaseFailure(result.Type, saved, end), end)], [], end));
        work.Add(new CoreIf(
            new CoreIsCase(new CoreRead(result, end), BuiltInTypes.Ok, end),
            save,
            [UndoTransaction(inside, end)],
            end));
        into.Add(new CoreIf(DatabaseFailed(opening, at), [Set(result, DatabaseFailure(result.Type, opening, at), at)], work, at));
        return new CoreRead(result, node.Span);
    }

    private List<CoreStatement> RunOnce(SyntaxNode body, CoreLocal database, CoreLocal result, TextSpan at)
    {
        CoreLocal counter = Temporary(CoreType.IntType, at);
        CoreLocal rounds = Temporary(CoreType.IntType, at);
        int id = _nextLoop++;
        _transaction = new OpenTransaction(database, result, id);
        _loops.Push(id);
        List<CoreStatement> block;
        try
        {
            block = LowerBlock(body);
        }
        finally
        {
            _loops.Pop();
            _transaction = null;
        }

        var one = new CoreConstant(CoreType.IntType, 1L, at);
        var step = new CorePrimitive(CoreOperation.AddInt, [new CoreRead(counter, at), one], CoreType.IntType, at) { IsLoopIncrement = true };
        var condition = new CorePrimitive(CoreOperation.Less, [new CoreRead(counter, at), new CoreRead(rounds, at)], CoreType.Bool, at);
        return
        [
            Set(counter, new CoreConstant(CoreType.IntType, 0L, at), at),
            Set(rounds, one, at),
            new CoreLoop(id, [], condition, block, [Set(counter, step, at)], at) { Counter = new CoreLoopCounter(counter, rounds) },
        ];
    }

    private static CoreAwait DatabaseWait(CoreDatabaseAction action, CoreLocal database, CoreType answer, TextSpan at) =>
        new(new CoreDatabaseCall(action, null, new CoreRead(database, at), null, null, answer, at), at);

    private static CoreDatabaseValue DatabaseFailed(CoreExpression answer, TextSpan at) =>
        new(CoreDatabasePart.Failed, [answer], CoreType.Bool, at);

    private static CoreConstruct DatabaseFailure(CoreType result, CoreExpression answer, TextSpan at) =>
        new(
            result,
            BuiltInTypes.Err,
            [
                new CoreConstruct(
                    result.Arguments[1],
                    DatabaseTypes.ErrorName,
                    [
                        new CoreDatabaseValue(CoreDatabasePart.FailureKind, [answer], CoreType.Text, at),
                        new CoreDatabaseValue(CoreDatabasePart.FailureMessage, [answer], CoreType.Text, at),
                    ],
                    at),
            ],
            at);

    private sealed record OpenTransaction(CoreLocal Database, CoreLocal Result, int Loop);
}
