using System.Collections.Immutable;
using Agni.Diagnostics;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private ImmutableList<object?> MaterializeSequence(CoreSequence sequence, TextSpan at)
    {
        var list = ImmutableList.CreateBuilder<object?>();
        foreach (object? item in Enumerate(sequence))
        {
            CheckListSize((long)list.Count + 1, at);
            list.Add(item);
        }

        return list.ToImmutable();
    }

    private IEnumerable<object?> Enumerate(CoreSequence sequence)
    {
        CoreFunction function = sequence.Function;
        Frame frame = NewFrame(function, sequence.Arguments);
        using IEnumerator<object?> body = ExecuteYielding(function.Body, frame).GetEnumerator();
        while (true)
        {
            EnterCall(function);
            string? outerOwner = _promiseOwner;
            bool hasItem;
            try
            {
                _promiseOwner = PromiseOwner(function);
                hasItem = body.MoveNext();
            }
            finally
            {
                _promiseOwner = outerOwner;
                _depth--;
            }

            if (!hasItem)
            {
                yield break;
            }

            yield return body.Current;
        }
    }

    private IEnumerable<object?> ExecuteYielding(IReadOnlyList<CoreStatement> statements, Frame frame)
    {
        frame.YieldFlow = Flow.Normal;
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreYield item:
                    Step();
                    yield return Evaluate(item.Value, frame);
                    break;
                case CoreIf choice:
                    Step();
                    foreach (object? value in ExecuteYielding(
                        (bool)Evaluate(choice.Condition, frame)! ? choice.Then : choice.Else, frame))
                    {
                        yield return value;
                    }

                    break;
                case CoreLoop loop:
                    Step();
                    foreach (object? value in ExecuteYieldingLoop(loop, frame))
                    {
                        yield return value;
                    }

                    break;
                case CoreSequenceLoop loop:
                    Step();
                    foreach (object? value in ExecuteSequenceLoop(loop, frame))
                    {
                        yield return value;
                    }

                    break;
                default:
                    frame.YieldFlow = Execute(statement, frame);
                    break;
            }

            if (frame.YieldFlow.Kind != FlowKind.Normal)
            {
                yield break;
            }
        }
    }

    private IEnumerable<object?> ExecuteYieldingLoop(CoreLoop loop, Frame frame)
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Step();
            foreach (object? value in ExecuteYielding(loop.Before, frame))
            {
                yield return value;
            }

            if (frame.YieldFlow.Kind != FlowKind.Normal || !(bool)Evaluate(loop.Condition, frame)!)
            {
                yield break;
            }

            foreach (object? value in ExecuteYielding(loop.Body, frame))
            {
                yield return value;
            }

            if (!ContinueLoop(loop.Id, frame))
            {
                yield break;
            }

            foreach (object? value in ExecuteYielding(loop.Next, frame))
            {
                yield return value;
            }

            if (frame.YieldFlow.Kind != FlowKind.Normal)
            {
                yield break;
            }
        }
    }

    private IEnumerable<object?> ExecuteSequenceLoop(CoreSequenceLoop loop, Frame frame)
    {
        var sequence = (CoreSequence)Evaluate(loop.Source, frame)!;
        using IEnumerator<object?> items = Enumerate(sequence).GetEnumerator();
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Step();
            foreach (object? value in ExecuteYielding(loop.Before, frame))
            {
                yield return value;
            }

            if (frame.YieldFlow.Kind != FlowKind.Normal || !items.MoveNext())
            {
                yield break;
            }

            if (loop.Item is { } item)
            {
                Store(frame, item, items.Current);
            }

            foreach (object? value in ExecuteYielding(loop.Body, frame))
            {
                yield return value;
            }

            if (!ContinueLoop(loop.Id, frame))
            {
                yield break;
            }
        }
    }

    private static bool ContinueLoop(int id, Frame frame)
    {
        Flow flow = frame.YieldFlow;
        if (flow.Kind == FlowKind.Normal)
        {
            return true;
        }

        if (flow.Kind == FlowKind.Return || flow.Loop != id)
        {
            return false;
        }

        frame.YieldFlow = Flow.Normal;
        return flow.Kind == FlowKind.Continue;
    }

    private sealed record CoreSequence(CoreFunction Function, object?[] Arguments);
}
