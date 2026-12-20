using Agni.Core;
using Agni.Runtime;

namespace Agni.Fallbacks;

internal sealed record TwinRun(CoreRunResult Fast, CoreRunResult Simple, string? Difference, string StopKey)
{
    public long Steps => Fast.Steps + Simple.Steps;

    public bool Compared => Fast.Outcome == CoreRunOutcome.Finished && Simple.Outcome == CoreRunOutcome.Finished;
}

internal static class TwinReplay
{
    public static string? Unsupported(CoreFunction simple, ForeignReach reach) =>
        simple.IsAsync ? "it is an async fn" :
        simple.IsSequence && simple.Parameters.Any(static p => p.Kind == CoreLocalKind.MutParameter) ? "it returns a sequence and changes a mut parameter" :
        reach.Reaches(simple.Name) ? "the simple function can call .NET" :
        null;

    public static async Task<TwinRun> CompareAsync(CoreProgram program, CoreFunction fast, CoreFunction simple, object[] values,
        CoreRunLimits limits, CancellationToken cancellationToken)
    {
        CoreRunResult first = await CallAsync(program, fast, values, limits, cancellationToken).ConfigureAwait(false);
        CoreRunResult second = await CallAsync(program, simple, values, limits, cancellationToken).ConfigureAwait(false);
        if (first.Outcome == CoreRunOutcome.Finished && second.Outcome == CoreRunOutcome.Finished)
        {
            bool differs = !AgniOrder.Equal(first.Value, second.Value, EqualData);
            return new TwinRun(first, second, differs ? fast.Name + " and " + simple.Name + " give different answers" : null, "assert failed");
        }

        if (first.Outcome == CoreRunOutcome.Stopped && second.Outcome == CoreRunOutcome.Finished)
        {
            return new TwinRun(first, second, fast.Name + " stopped: " + first.StopMessage, StopReason.Key(first.StopMessage));
        }

        if (second.Outcome == CoreRunOutcome.Stopped && first.Outcome == CoreRunOutcome.Finished)
        {
            return new TwinRun(first, second, simple.Name + " stopped: " + second.StopMessage, StopReason.Key(second.StopMessage));
        }

        return new TwinRun(first, second, null, string.Empty);
    }

    private static Task<CoreRunResult> CallAsync(CoreProgram program, CoreFunction target, object[] values,
        CoreRunLimits limits, CancellationToken cancellationToken)
    {
        if (target.IsSequence)
        {
            const string listed = "$replay_twin_list";
            var at = target.NameSpan;
            var produce = new CoreCall(target.Name, [.. target.Parameters.Select(p => new CoreRead(p, at))], target.ReturnType, at);
            var items = new CorePrimitive(CoreOperation.SequenceToList, [produce], CoreType.ListOf(target.ReturnType.Arguments[0]), at);
            var collect = new CoreFunction(listed, CoreFunctionKind.Function, false, target.Parameters, items.Type, target.Locals,
                [new CoreJump(CoreJumpKind.Return, null, items, at)], at, at)
            {
                EntryChecks = [.. target.EntryChecks, .. target.SequenceEntryChecks],
            };
            return CoreInterpreter.CallAsync(program with { Functions = [.. program.Functions, collect] }, listed, values,
                TextWriter.Null, limits, cancellationToken);
        }

        if (!target.Parameters.Any(static p => p.Kind == CoreLocalKind.MutParameter))
        {
            return CoreInterpreter.CallAsync(program, target.Name, values, TextWriter.Null, limits, cancellationToken);
        }

        const string name = "$replay_twin";
        var span = target.NameSpan;
        CoreExpression[] arguments = [.. target.Parameters.Select(p => p.Kind == CoreLocalKind.MutParameter
            ? (CoreExpression)new CoreRef(p, span) : new CoreRead(p, span))];
        var call = new CoreCall(target.Name, arguments, target.ReturnType, span);
        var outputs = new CorePrimitive(CoreOperation.ListMake,
            [call, .. target.Parameters.Where(static p => p.Kind == CoreLocalKind.MutParameter).Select(p => new CoreRead(p, span))],
            CoreType.ListOf(CoreType.Nothing), span);
        var wrapper = new CoreFunction(name, CoreFunctionKind.Function, false, target.Parameters, outputs.Type, target.Locals,
            [new CoreJump(CoreJumpKind.Return, null, outputs, span)], span, span)
        {
            EntryChecks = target.EntryChecks,
        };
        return CoreInterpreter.CallAsync(program with { Functions = [.. program.Functions, wrapper] }, name, values,
            TextWriter.Null, limits, cancellationToken);
    }

    private static bool EqualData(object left, object right) => (left, right) switch
    {
        (CoreDataValue a, CoreDataValue b) => a.Type == b.Type && a.Case == b.Case && a.Fields.Count == b.Fields.Count
            && a.Fields.Zip(b.Fields).All(pair => AgniOrder.Equal(pair.First, pair.Second, EqualData)),
        _ => Equals(left, right),
    };

    public const string UnsupportedEquality = "the comparison needs answers and mut outputs that support equality. Sequence collection is limited to the outer return";

    public static bool SupportsReturnEquality(CoreProgram program, CoreFunction function) =>
        SupportsEquality(program, function.IsSequence ? function.ReturnType.Arguments[0] : function.ReturnType);

    public static bool SupportsEquality(CoreProgram program, CoreType type) => SupportsEquality(program, type, new HashSet<string>(StringComparer.Ordinal));

    private static bool SupportsEquality(CoreProgram program, CoreType type, HashSet<string> visited) => type.Kind switch
    {
        CoreTypeKind.Nothing or CoreTypeKind.Bool or CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Byte or CoreTypeKind.Text => true,
        CoreTypeKind.List => SupportsEquality(program, type.Arguments[0], visited),
        CoreTypeKind.Record or CoreTypeKind.Choice => !visited.Add(type.Name) || program.FindDataType(type.Name) is { } data
            && data.Cases.All(c => c.Fields.All(f => SupportsEquality(program, f.Type, visited))),
        _ => false,
    };
}
