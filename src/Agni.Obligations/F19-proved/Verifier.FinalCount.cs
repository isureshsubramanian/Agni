using Agni.Core;

namespace Agni.Obligations;

public static partial class Verifier
{
    private static ObligationSet WithEveryFunction(CoreProgram program, ObligationSet set, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var known = set.Functions.Select(static f => f.Name).ToHashSet(StringComparer.Ordinal);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        FunctionSummary[] lost = [.. program.Functions
            .Where(f => !known.Contains(f.Name) && !CoreWalk.IsPromiseHelper(f.Name) && !CoreDataNames.IsHelper(f.Name)
                && !(tasks.OwnerOf(f.Name) is { } owner && known.Contains(owner)) && IsNamedOrLifted(f.Name, only))
            .Select(static f => new FunctionSummary(f.Name, null, Limits.NotFollowed))];
        return lost.Length == 0 ? set : set with { Functions = [.. set.Functions, .. lost] };
    }

    private static void AddMissingOperations(
        CoreProgram program, IEnumerable<FunctionSummary> functions, List<OverflowVerdict> verdicts, List<ObligationResult> results, IReadOnlySet<string>? only, CancellationToken cancellationToken)
    {
        var summaries = functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
        var answered = new HashSet<CorePrimitive>(results
            .Where(static r => r.Obligation.Operation is not { Operation: CoreOperation.DivideInt } || r.Obligation.Kind == ObligationKind.Overflow)
            .Select(static r => r.Obligation.Operation).OfType<CorePrimitive>(), ReferenceEqualityComparer.Instance);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction function in program.Functions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (function.Kind != CoreFunctionKind.Function || function.IsLemma || IsPackageCode(program, function))
            {
                continue;
            }

            string owner = summaries.ContainsKey(function.Name) ? function.Name : tasks.OwnerOf(function.Name) ?? function.Name;
            if (!summaries.TryGetValue(owner, out FunctionSummary? summary) || !IsNamedOrLifted(owner, only))
            {
                continue;
            }

            var neverRun = new HashSet<CoreExpression>(
                CoreWalk.Statements(function.Body).OfType<CoreProof>().SelectMany(static p => CoreWalk.Expressions([p])), ReferenceEqualityComparer.Instance);
            foreach (CorePrimitive operation in CoreWalk.Expressions(function.Body).OfType<CorePrimitive>().Distinct<CorePrimitive>(ReferenceEqualityComparer.Instance))
            {
                if (operation is { Span.Length: > 0, IsLoopIncrement: false } && MayStop(operation) && !neverRun.Contains(operation) && !answered.Contains(operation))
                {
                    verdicts.Add(new OverflowVerdict(owner, operation, false, summary.TooComplex ?? Limits.NoPathToOperation));
                }
            }
        }
    }

    private static Dictionary<string, string> MissingPromiseChecks(
        CoreProgram program, Dictionary<string, FunctionSummary> walked, HashSet<string> walkedTests, List<ObligationResult> results, CancellationToken cancellationToken)
    {
        var answered = new HashSet<CoreCheck>(results.Select(static r => r.Obligation.Check).OfType<CoreCheck>(), ReferenceEqualityComparer.Instance);
        var missing = new Dictionary<string, string>(StringComparer.Ordinal);
        ParallelTasks tasks = ParallelTasks.Of(program, cancellationToken);
        foreach (CoreFunction caller in program.Functions.Concat(program.Tests))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (caller.IsLemma || IsPackageCode(program, caller) || CoreWalk.IsPromiseHelper(caller.Name) || CoreDataNames.IsHelper(caller.Name))
            {
                continue;
            }

            FunctionSummary? summary = walked.GetValueOrDefault(caller.Name) ?? (tasks.OwnerOf(caller.Name) is { } owner ? walked.GetValueOrDefault(owner) : null);
            string reason = caller.Kind == CoreFunctionKind.Test
                ? (walkedTests.Contains(caller.Name) ? LoopVerdicts.NotReached : Limits.TooManyPaths)
                : summary is null ? Limits.NotFollowed : summary.TooComplex ?? LoopVerdicts.NotReached;
            foreach (CoreCheck check in PromiseChecksOf(caller.Body))
            {
                if (check.Condition is CoreCall { Function: { } helper } && !answered.Contains(check))
                {
                    missing.TryAdd(helper, (check.Kind == CoreCheckKind.Requires ? "the call on " + Where(program, check.Span) + " in " + program.ShownName(caller.Name) : AtReturn(program, caller, check.Condition.Span)) + ": " + reason);
                }
            }
        }

        return missing;
    }

    private static IEnumerable<CoreCheck> PromiseChecksOf(IEnumerable<CoreStatement> body)
    {
        var inProof = new HashSet<CoreStatement>(CoreWalk.Statements(body).OfType<CoreProof>().SelectMany(static p => CoreWalk.Statements(p.Steps)), ReferenceEqualityComparer.Instance);
        return CoreWalk.Statements(body).OfType<CoreCheck>().Where(c => c.Kind is CoreCheckKind.Requires or CoreCheckKind.Ensures && !inProof.Contains(c));
    }

    internal static bool MayStop(CorePrimitive primitive) => primitive.Operation switch
    {
        CoreOperation.ListSlice or CoreOperation.ListGet or CoreOperation.ListSet => primitive.Written,
        CoreOperation.DivideInt => primitive.Arguments is not [_, CoreConstant { Value: long and not (0 or -1) }],
        CoreOperation.RemainderInt => primitive.Arguments is not [_, CoreConstant { Value: long and not 0 }],
        CoreOperation.ShiftLeft or CoreOperation.ShiftRight => primitive.Arguments is not [_, CoreConstant { Value: long and >= 0 and <= 63 }],
        CoreOperation.TextSplit or CoreOperation.TextReplace => primitive.Arguments is not [_, CoreConstant { Value: string { Length: > 0 } }, ..],
        CoreOperation.BitAnd or CoreOperation.BitOr or CoreOperation.BitXor or CoreOperation.BitNot or CoreOperation.AddFloat
            or CoreOperation.SubtractFloat or CoreOperation.MultiplyFloat or CoreOperation.DivideFloat or CoreOperation.RemainderFloat
            or CoreOperation.NegateFloat or CoreOperation.Equal or CoreOperation.NotEqual or CoreOperation.Less or CoreOperation.LessEqual
            or CoreOperation.Greater or CoreOperation.GreaterEqual or CoreOperation.Not or CoreOperation.IntToFloat or CoreOperation.ByteToInt
            or CoreOperation.TextOf or CoreOperation.Concat or CoreOperation.Print or CoreOperation.QuoteText or CoreOperation.ListMake
            or CoreOperation.ListLength or CoreOperation.ListPush or CoreOperation.SetAdd or CoreOperation.SetRemove or CoreOperation.MapValue
            or CoreOperation.MapMake or CoreOperation.MapLength or CoreOperation.MapGet or CoreOperation.MapSet or CoreOperation.MapContains
            or CoreOperation.MapKeys or CoreOperation.ListTryGet or CoreOperation.SetMake or CoreOperation.SetLength or CoreOperation.SetContains
            or CoreOperation.SetItems or CoreOperation.CaptureMake or CoreOperation.CaptureGet or CoreOperation.CallValue or CoreOperation.CompareText
            or CoreOperation.FirstVisit or CoreOperation.ListSameItems or CoreOperation.HashItem or CoreOperation.CombineItemHashes
            or CoreOperation.TextLength or CoreOperation.TextContains or CoreOperation.TextStartsWith or CoreOperation.TextEndsWith
            or CoreOperation.FloatIsNaN or CoreOperation.FloatIsFinite or CoreOperation.SequenceToList or CoreOperation.ListSort
            or CoreOperation.ListIsSorted or CoreOperation.ListSameItemsGeneric or CoreOperation.TaskStart or CoreOperation.DeepShare
            or CoreOperation.KeeperMake or CoreOperation.KeeperGet or CoreOperation.KeeperSet or CoreOperation.KeeperEnter
            or CoreOperation.KeeperLeave or CoreOperation.TextTrim or CoreOperation.TextToUpper or CoreOperation.TextToLower or CoreOperation.TextFind
            or CoreOperation.TextLines or CoreOperation.TextJoin or CoreOperation.TextToInt or CoreOperation.TextToFloat or CoreOperation.JsonOpen
            or CoreOperation.JsonFailures or CoreOperation.JsonIsGood or CoreOperation.JsonFinish or CoreOperation.JsonReport
            or CoreOperation.JsonErrorKind or CoreOperation.JsonErrorCount or CoreOperation.JsonErrorPlace or CoreOperation.JsonErrorMessage
            or CoreOperation.JsonIsNull or CoreOperation.JsonReadInt or CoreOperation.JsonReadIntText or CoreOperation.JsonReadFloat
            or CoreOperation.JsonReadBool or CoreOperation.JsonReadByte or CoreOperation.JsonReadText or CoreOperation.JsonBeginList
            or CoreOperation.JsonNextItem or CoreOperation.JsonBeginMap or CoreOperation.JsonNextEntry or CoreOperation.JsonEntryKey
            or CoreOperation.JsonBeginRecord or CoreOperation.JsonNextField or CoreOperation.JsonReadName or CoreOperation.JsonFindKind
            or CoreOperation.JsonStart or CoreOperation.JsonWritten or CoreOperation.JsonWrittenText or CoreOperation.JsonWritePlace
            or CoreOperation.JsonWriteMessage or CoreOperation.JsonWriteInt or CoreOperation.JsonWriteIntText or CoreOperation.JsonWriteFloat
            or CoreOperation.JsonWriteBool or CoreOperation.JsonWriteByte or CoreOperation.JsonWriteText or CoreOperation.JsonWriteNull
            or CoreOperation.JsonOpenList or CoreOperation.JsonOpenObject or CoreOperation.JsonItem or CoreOperation.JsonField
            or CoreOperation.JsonEntry or CoreOperation.JsonClose => false,
        _ => true,
    };
}
