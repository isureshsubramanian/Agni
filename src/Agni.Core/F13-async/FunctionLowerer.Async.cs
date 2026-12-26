using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreExpression LowerAwait(SyntaxNode expression, SyntaxNode operand, List<CoreStatement> into)
    {
        if (TryLowerParallel(expression, operand, into, out CoreExpression parallel))
        {
            return parallel;
        }

        if (_file.DatabaseCalls.TryGetValue(Unwrap(operand), out DatabaseCall? database))
        {
            return LowerDatabaseCall(expression, Unwrap(operand), database, into);
        }

        if (_file.WebCalls.Calls.TryGetValue(Unwrap(operand), out WebCallUse? web))
        {
            return LowerWebCall(expression, Unwrap(operand), web, into);
        }

        if (_file.WebCalls.Files.Calls.TryGetValue(Unwrap(operand), out FileCallUse? kept) && ReferenceEquals(kept.Function, FileFunctions.Keep))
        {
            return LowerKeep(expression, Unwrap(operand), kept, into);
        }

        if (_file.WebCalls.Tests.Calls.TryGetValue(Unwrap(operand), out WebTestUse? test) && test.Function.IsAsync)
        {
            return LowerAwaitedWebTest(expression, Unwrap(operand), test, into);
        }

        if (Unwrap(operand) is { Kind: SyntaxKind.TransactionExpression } transaction)
        {
            return LowerTransaction(transaction, into);
        }

        CoreExpression call = Compute(operand, into);
        if (call is not (CoreCall or CoreForeignCall or CorePrimitive { Operation: CoreOperation.WebServe }))
        {
            throw Unexpected(expression, "waits for something that is not a call of an async function");
        }

        var awaited = new CoreAwait(call, expression.Span);
        if (call.Type == CoreType.Nothing)
        {
            into.Add(new CoreDo(awaited, expression.Span));
            return CallAlreadyDone;
        }

        CoreLocal result = Temporary(call.Type, expression.Span);
        into.Add(Set(result, awaited, expression.Span));
        return new CoreRead(result, expression.Span);
    }
}
