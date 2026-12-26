using System.Text;
using Agni.Diagnostics;
using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private readonly CoreProgram _program;
    private readonly TextWriter _output;
    private readonly CoreRunLimits _limits;
    private readonly CancellationToken _cancellationToken;
    private readonly bool _countExpressions;
    private readonly CoreFunction? _trackedMain;
    private readonly Dictionary<string, CoreFunction> _functions;
    private long _steps;
    private int _depth;
    private string? _promiseOwner;

    public CoreMachine(CoreProgram program, TextWriter output, CoreRunLimits limits, CancellationToken cancellationToken, bool countExpressions = false)
    {
        _program = program;
        _output = output;
        _limits = limits;
        _cancellationToken = cancellationToken;
        _countExpressions = countExpressions;
        _trackedMain = limits.MainCalled is null ? null : program.Main;
        _functions = program.Functions.ToDictionary(f => f.Name, StringComparer.Ordinal);
    }

    private string? _observedEnsures;
    private bool _ensuresFailed;

    public CoreRunResult Run(CoreFunction function, object?[] arguments, bool isMain, bool observeEnsures = false)
    {
        _observedEnsures = observeEnsures ? function.Name : null;
        _openVisit = null;
        try
        {
            object? value = Invoke(function, [.. arguments.Select(TextBoundary.Repair)], fromOutside: true);
            NoVisitLeftOpen();
            int exitCode = isMain && value is long code ? ExitCode(function, code) : 0;
            return new CoreRunResult(CoreRunOutcome.Finished, exitCode, null, value, _steps) { EnsuresFailed = _ensuresFailed };
        }
        catch (StopSignal stop)
        {
            return new CoreRunResult(CoreRunOutcome.Stopped, ProgramStop.ExitCode, stop.Message, null, _steps) { TextIndexPromise = stop.TextIndexPromise };
        }
        catch (LimitSignal limit)
        {
            return new CoreRunResult(limit.Outcome, null, limit.Message, null, _steps);
        }
    }

    private int ExitCode(CoreFunction main, long code) =>
        CheckedProgram.IsExitCode(code)
            ? (int)code
            : throw new StopSignal(ProgramStop.Format(StopKind.ExitCodeOutOfRange, _program.Locate(main.NameSpan), CheckedProgram.ExitCodeDetails(code, main.Name)));

    private object? Invoke(CoreFunction function, object?[] arguments, bool fromOutside = false)
    {
        if (function.Library is { } imported)
        {
            throw new LimitSignal(CoreRunOutcome.PackageCall,
                $"The reference interpreter does not run package code: a call into {imported.Package} {imported.Version}.{imported.Member}.");
        }

        EnterCall(function);
        if (ReferenceEquals(function, _trackedMain))
        {
            _limits.MainCalled?.Invoke();
        }

        string? outerOwner = _promiseOwner;
        try
        {
            var frame = NewFrame(function, arguments);
            if (fromOutside)
            {
                Execute(function.EntryChecks, frame);
            }

            _promiseOwner = PromiseOwner(function);
            if (function.IsSequence)
            {
                if (fromOutside)
                {
                    Execute(function.SequenceEntryChecks, frame);
                }

                return new CoreSequence(function, [.. function.Parameters.Select(p => Load(frame, p))]);
            }

            Execute(function.Body, frame);
            return frame.Result;
        }
        finally
        {
            _promiseOwner = outerOwner;
            _depth--;
        }
    }

    private void EnterCall(CoreFunction function)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (_depth >= _limits.MaxCallDepth)
        {
            throw new LimitSignal(
                CoreRunOutcome.TooDeep,
                $"The reference interpreter stopped: calls nested more than {_limits.MaxCallDepth} deep, in '{_program.ShownName(function.Name)}'.");
        }

        _depth++;
    }

    private static Frame NewFrame(CoreFunction function, object?[] arguments)
    {
        var frame = new Frame(new object?[function.Locals.Count]);
        Array.Copy(arguments, frame.Locals, arguments.Length);
        WrapReferences(function, frame.Locals);
        return frame;
    }

    private void Step()
    {
        _steps++;
        if (_steps > _limits.StepBudget)
        {
            throw new LimitSignal(
                CoreRunOutcome.OutOfSteps,
                $"The reference interpreter stopped: the budget of {_limits.StepBudget} steps is used up.");
        }
    }

    private Flow Execute(IReadOnlyList<CoreStatement> statements, Frame frame)
    {
        foreach (CoreStatement statement in statements)
        {
            Flow flow = Execute(statement, frame);
            if (flow.Kind != FlowKind.Normal)
            {
                return flow;
            }
        }

        return Flow.Normal;
    }

    private Flow Execute(CoreStatement statement, Frame frame)
    {
        Step();
        switch (statement)
        {
            case CoreSet set:
                Store(frame, set.Local, Evaluate(set.Value, frame));
                return Flow.Normal;
            case CoreDo run:
                Evaluate(run.Value, frame);
                return Flow.Normal;
            case CoreIf choice:
                return Execute((bool)Evaluate(choice.Condition, frame)! ? choice.Then : choice.Else, frame);
            case CoreLoop loop:
                return ExecuteLoop(loop, frame);
            case CoreSequenceLoop loop:
                using (IEnumerator<object?> body = ExecuteSequenceLoop(loop, frame).GetEnumerator())
                {
                    if (body.MoveNext())
                    {
                        throw new InvalidOperationException("A sequence loop yielded outside a sequence function.");
                    }

                    return frame.YieldFlow;
                }
            case CoreJump jump:
                if (jump.Kind == CoreJumpKind.Return)
                {
                    frame.Result = jump.Value is null ? null : Evaluate(jump.Value, frame);
                    return Flow.Return;
                }

                return new Flow(jump.Kind == CoreJumpKind.Break ? FlowKind.Break : FlowKind.Continue, jump.Loop ?? -1);
            case CoreCheck check:
                if (check.Kind == CoreCheckKind.Failed)
                {
                    throw Stop(check.ShowsSettings ? StopKind.SettingsWrong : StopKind.UnwrappedFailure, check.Span, (string)Evaluate(check.Condition, frame)!);
                }

                if (!(bool)Evaluate(check.Condition, frame)!)
                {
                    if (check.Kind == CoreCheckKind.Ensures && string.Equals(check.Promiser, _observedEnsures, StringComparison.Ordinal))
                    {
                        _ensuresFailed = true;
                        return Flow.Normal;
                    }

                    if (check.Kind is CoreCheckKind.Ensures or CoreCheckKind.Requires && _depth == 1 && _limits.PassOverLines is { } passOver
                        && check.Condition is CoreCall { Function: var helper } && passOver.Contains(helper))
                    {
                        return Flow.Normal;
                    }

                    throw check.Kind switch
                    {
                        CoreCheckKind.Present => Stop(StopKind.AbsentValue, check.Span, string.Empty),
                        CoreCheckKind.Requires => Stop(StopKind.RequiresBroken, check.Span, PromiseChecks.RequiresDetails(_program.ShownName(check.Promiser), check.Description)),
                        CoreCheckKind.Ensures => Stop(StopKind.EnsuresBroken, check.Span, PromiseChecks.EnsuresDetails(_program.ShownName(check.Promiser), check.Description)),
                        CoreCheckKind.Invariant => Stop(StopKind.InvariantBroken, check.Span, PromiseChecks.InvariantDetails(check.Promiser, check.Description)),
                        CoreCheckKind.RangeRule => Stop(StopKind.RangeRuleBroken, check.Span, RangeChecks.RuleDetails(check.Promiser, check.Description)),
                        CoreCheckKind.KeeperMade => Stop(StopKind.InvariantBroken, check.Span, KeeperChecks.MadeDetails(check.Promiser, check.Description)),
                        CoreCheckKind.KeeperVisitEnd => Stop(StopKind.InvariantBroken, check.Span, KeeperChecks.VisitDetails(check.Promiser, check.Description)),
                        _ => Stop(StopKind.AssertFailed, check.Span, check.Description),
                    };
                }

                return Flow.Normal;
            case CoreProof:
                return Flow.Normal;
            default:
                throw new NotSupportedException($"Unknown core statement {statement.GetType().Name}.");
        }
    }

    private Flow ExecuteLoop(CoreLoop loop, Frame frame)
    {
        while (true)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            Step();
            Flow before = Execute(loop.Before, frame);
            if (before.Kind != FlowKind.Normal)
            {
                return before;
            }

            if (!(bool)Evaluate(loop.Condition, frame)!)
            {
                return Flow.Normal;
            }

            Flow body = Execute(loop.Body, frame);
            if (body.Kind == FlowKind.Return || (body.Kind != FlowKind.Normal && body.Loop != loop.Id))
            {
                return body;
            }

            if (body.Kind == FlowKind.Break)
            {
                return Flow.Normal;
            }

            Flow next = Execute(loop.Next, frame);
            if (next.Kind != FlowKind.Normal)
            {
                return next;
            }
        }
    }

    private object? Evaluate(CoreExpression expression, Frame frame)
    {
        if (_countExpressions)
        {
            Step();
        }

        switch (expression)
        {
            case CoreConstant constant:
                return constant.Value;
            case CoreRead read:
                return Load(frame, read.Local);
            case CoreRef reference:
                return Reference(frame, reference.Local);
            case CoreChoose choose:
                return (bool)Evaluate(choose.Condition, frame)! ? Evaluate(choose.WhenTrue, frame) : Evaluate(choose.WhenFalse, frame);
            case CoreInterfaceCall dispatch:
                return Dispatch(dispatch, frame);
            case CoreCall call:
                CoreFunction function = _functions.TryGetValue(call.Function, out CoreFunction? found)
                    ? found
                    : throw new InvalidOperationException($"The program has no function named '{call.Function}'.");
                return Invoke(function, EvaluateAll(call.Arguments, frame));
            case CorePrimitive { Operation: CoreOperation.FirstVisit } visit:
                object?[] visited = EvaluateAll(visit.Arguments, frame);
                frame.Visited = VisitedValues.Ensure(frame.Visited);
                return frame.Visited.First((long)visited[0]!, visited[1]!);
            case CorePrimitive { Operation: CoreOperation.CallValue } callValue:
                object?[] arguments = EvaluateAll(callValue.Arguments, frame);
                return ApplyCollection(callValue, arguments);
            case CorePrimitive { Operation: CoreOperation.KeeperMake or CoreOperation.KeeperGet or CoreOperation.KeeperSet or CoreOperation.KeeperEnter or CoreOperation.KeeperLeave } keeper:
                return ApplyKeeper(keeper, EvaluateAll(keeper.Arguments, frame));
            case CorePrimitive primitive:
                return Apply(primitive, EvaluateAll(primitive.Arguments, frame));
            case CoreAwait awaited:
                return Waited(Evaluate(awaited.Call, frame));
            case CoreForeignCall foreign:
                ForeignOutcome outcome = ForeignInvoker.Invoke(foreign, EvaluateAll(foreign.Arguments, frame), _program.Locate(foreign.Span), _output, AdaptForeignCallback, _cancellationToken);
                return outcome.StopMessage is null ? outcome.Value : throw new StopSignal(outcome.StopMessage);
            case CoreConstruct or CoreIsCase or CoreGetField:
                return EvaluateData(expression, frame);
            case CoreDatabaseCall or CoreDatabaseValue:
                throw new LimitSignal(CoreRunOutcome.DatabaseCall, CoreDatabaseNames.NotInterpreted);
            case CoreFunctionValue made:
                return new CoreClosure(
                    _functions.TryGetValue(made.Function, out CoreFunction? target) ? target : throw new InvalidOperationException($"The program has no function named '{made.Function}'."),
                    made.Captures is null ? null : (object?[])Evaluate(made.Captures, frame)!);
            default:
                throw new NotSupportedException($"Unknown core expression {expression.GetType().Name}.");
        }
    }

    internal static bool IsControlSignal(Exception error) => error is StopSignal or LimitSignal;

    private Delegate AdaptForeignCallback(object? value, Type delegateType)
    {
        if (value is Delegate callback)
        {
            return ForeignCallbacks.FromInterpreter(delegateType,
                arguments => callback.GetType().GetMethod("Invoke")!.Invoke(callback, System.Reflection.BindingFlags.DoNotWrapExceptions, null,
                    [.. arguments.Select(TextBoundary.Repair)], null));
        }

        var closure = (CoreClosure)value!;
        return ForeignCallbacks.FromInterpreter(delegateType, arguments =>
        {
            object?[] repaired = [.. arguments.Select(TextBoundary.Repair)];
            return Invoke(closure.Function, closure.Captures is null ? repaired : [closure.Captures, .. repaired], fromOutside: true);
        });
    }

    private object?[] EvaluateAll(IReadOnlyList<CoreExpression> expressions, Frame frame)
    {
        var values = new object?[expressions.Count];
        for (int i = 0; i < values.Length; i++)
        {
            values[i] = Evaluate(expressions[i], frame);
        }

        return values;
    }

    private object? Apply(CorePrimitive primitive, object?[] a)
    {
        TextSpan at = primitive.Span;
        switch (primitive.Operation)
        {
            case CoreOperation.AddInt:
                return AddInt((long)a[0]!, (long)a[1]!, at);
            case CoreOperation.SubtractInt:
                return SubtractInt((long)a[0]!, (long)a[1]!, at);
            case CoreOperation.MultiplyInt:
                return MultiplyInt((long)a[0]!, (long)a[1]!, at);
            case CoreOperation.DivideInt:
                return DivideInt((long)a[0]!, (long)a[1]!, "/", at);
            case CoreOperation.RemainderInt:
                return DivideInt((long)a[0]!, (long)a[1]!, "%", at);
            case CoreOperation.NegateInt:
                long value = (long)a[0]!;
                return value == long.MinValue
                    ? throw Stop(StopKind.Overflow, at, "-(" + AgniText.OfInt(value) + ")")
                    : -value;
            case CoreOperation.BitAnd:
                return (long)a[0]! & (long)a[1]!;
            case CoreOperation.BitOr:
                return (long)a[0]! | (long)a[1]!;
            case CoreOperation.BitXor:
                return (long)a[0]! ^ (long)a[1]!;
            case CoreOperation.BitNot:
                return ~(long)a[0]!;
            case CoreOperation.ShiftLeft when _promiseOwner is { } owner:
                return PromiseShift((long)a[0]!, (long)a[1]!, owner, at);
            case CoreOperation.ShiftLeft:
                return Shift((long)a[0]!, "<<", (long)a[1]!, at);
            case CoreOperation.ShiftRight:
                return Shift((long)a[0]!, ">>", (long)a[1]!, at);
            case CoreOperation.AddFloat:
                return (double)a[0]! + (double)a[1]!;
            case CoreOperation.SubtractFloat:
                return (double)a[0]! - (double)a[1]!;
            case CoreOperation.MultiplyFloat:
                return (double)a[0]! * (double)a[1]!;
            case CoreOperation.DivideFloat:
                return (double)a[0]! / (double)a[1]!;
            case CoreOperation.RemainderFloat:
                return (double)a[0]! % (double)a[1]!;
            case CoreOperation.NegateFloat:
                return -(double)a[0]!;
            case CoreOperation.FloatIsNaN:
                return double.IsNaN((double)a[0]!);
            case CoreOperation.FloatIsFinite:
                return double.IsFinite((double)a[0]!);
            case CoreOperation.Equal:
                return AgniOrder.Equal(a[0], a[1], EqualData);
            case CoreOperation.NotEqual:
                return !AgniOrder.Equal(a[0], a[1], EqualData);
            case CoreOperation.Less:
            case CoreOperation.LessEqual:
            case CoreOperation.Greater:
            case CoreOperation.GreaterEqual:
                return primitive.Operation switch
                {
                    CoreOperation.Less => AgniOrder.Less(a[0], a[1]),
                    CoreOperation.LessEqual => AgniOrder.LessOrEqual(a[0], a[1]),
                    CoreOperation.Greater => AgniOrder.Less(a[1], a[0]),
                    _ => AgniOrder.LessOrEqual(a[1], a[0]),
                };
            case CoreOperation.Not:
                return !(bool)a[0]!;
            case CoreOperation.IntToFloat:
                return (double)(long)a[0]!;
            case CoreOperation.RoundToInt:
                return RoundToInt((double)a[0]!, at);
            case CoreOperation.ByteToInt:
                return (long)(byte)a[0]!;
            case CoreOperation.TextOf:
                CoreType textType = primitive.Arguments[0].Type;
                return a.Length == 2 || textType.Kind is CoreTypeKind.Interface or CoreTypeKind.TypeParameter
                    ? FormatInterfaceValue(a[0], a.Length == 2 ? (string)a[1]! : string.Empty)
                    : CoreText.Of(a[0]!, textType);
            case CoreOperation.Concat:
                if (a.Length > 1 && a.Sum(static piece => (long)((string)piece!).Length) > SizeLimit.LargestText)
                {
                    throw Stop(StopKind.TooLarge, at, SizeLimit.Details("text", "UTF-16 code units", SizeLimit.LargestText));
                }

                var text = new StringBuilder();
                foreach (object? piece in a)
                {
                    text.Append((string)piece!);
                }

                return text.ToString();
            case CoreOperation.ListSort:
                return System.Collections.Immutable.ImmutableList.CreateRange(
                    AgniOrder.Sort((System.Collections.Immutable.ImmutableList<object?>)a[0]!));
            case CoreOperation.SequenceToList:
                return MaterializeSequence((CoreSequence)a[0]!, at);
            case CoreOperation.Print:
                _output.Write(string.Concat((string)a[0]!, ProgramOutput.LineEnd));
                return null;
            case CoreOperation.QuoteText:
                return DataText.Quote((string)a[0]!);
            case CoreOperation.CompareText:
                return AgniText.Compare((string)a[0]!, (string)a[1]!);
            case CoreOperation.TextLength or CoreOperation.TextPart or CoreOperation.TextAt
                or CoreOperation.TextContains or CoreOperation.TextStartsWith or CoreOperation.TextEndsWith:
                return ApplyText(primitive, a);
            case CoreOperation.TextTrim or CoreOperation.TextToUpper or CoreOperation.TextToLower or CoreOperation.TextFind
                or CoreOperation.TextSplit or CoreOperation.TextLines or CoreOperation.TextReplace or CoreOperation.TextJoin
                or CoreOperation.TextToInt or CoreOperation.TextToFloat:
                return ApplyTextFunction(primitive, a);
            case CoreOperation.WebValueFits or CoreOperation.WebNow or CoreOperation.SecretSame:
                return ApplyWebValue(primitive.Operation, a);
            case >= CoreOperation.WebAddressText and <= CoreOperation.WebAnswerBody:
                return ApplyWebCall(primitive, a);
            case >= CoreOperation.SiteLink and <= CoreOperation.FilesRead:
                return ApplyFileRoute(primitive, a);
            case >= CoreOperation.WebTestServer and <= CoreOperation.WebTestProblem:
                return ApplyWebTest(primitive.Operation, a);
            case >= CoreOperation.SettingsValue and <= CoreOperation.SettingsCase:
                return ApplySettings(primitive.Operation, a);
            case CoreOperation.WebServe:
                return null;
            case CoreOperation.WebLog:
                WriteLog(a);
                return null;
            case >= CoreOperation.JsonOpen:
                return ApplyJson(primitive.Operation, a);
            case CoreOperation.TaskStart or CoreOperation.DeepShare:
                return ApplyParallel(primitive, a);
            default:
                return ApplyCollection(primitive, a);
        }
    }

    private long AddInt(long left, long right, TextSpan at)
    {
        long sum = unchecked(left + right);
        return ((left ^ sum) & (right ^ sum)) < 0 ? throw Overflow(left, "+", right, at) : sum;
    }

    private long SubtractInt(long left, long right, TextSpan at)
    {
        long difference = unchecked(left - right);
        return ((left ^ right) & (left ^ difference)) < 0 ? throw Overflow(left, "-", right, at) : difference;
    }

    private long MultiplyInt(long left, long right, TextSpan at)
    {
        long high = Math.BigMul(left, right, out long low);
        return high != (low >> 63) ? throw Overflow(left, "*", right, at) : low;
    }

    private long DivideInt(long left, long right, string op, TextSpan at)
    {
        if (right == 0)
        {
            throw Stop(StopKind.DivisionByZero, at, Expression(left, op, right));
        }

        if (op != "/")
        {
            return right == -1 ? 0 : left % right;
        }

        if (right == -1 && left == long.MinValue)
        {
            throw Overflow(left, op, right, at);
        }

        return left / right;
    }

    private long RoundToInt(double value, TextSpan at) =>
        CheckedProgram.TryRound(value, out long rounded)
            ? rounded
            : throw Stop(StopKind.DecimalDoesNotFit, at, CheckedProgram.RoundDetails(value));

    private static string? PromiseOwner(CoreFunction function) =>
        MathsShiftPlaces.Has(function.Name) ? function.Name : null;

    private long PromiseShift(long value, long count, string owner, TextSpan at)
    {
        long shifted = Shift(value, "<<", count, at);
        return CheckedProgram.LosesBits(value, count)
            ? throw Stop(StopKind.PromiseBitsLost, at, CheckedProgram.BitsLostDetails(MathsShiftPlaces.Where(_program, owner)))
            : shifted;
    }

    private long Shift(long value, string op, long count, TextSpan at)
    {
        if (!CheckedProgram.IsShiftCount(count))
        {
            throw Stop(StopKind.ShiftOutOfRange, at, CheckedProgram.ShiftDetails(value, op, count));
        }

        return op == "<<" ? value << (int)count : value >> (int)count;
    }

    private static string Expression(long left, string op, long right) =>
        AgniText.OfInt(left) + " " + op + " " + AgniText.OfInt(right);

    private StopSignal Overflow(long left, string op, long right, TextSpan at) =>
        Stop(StopKind.Overflow, at, Expression(left, op, right));

    private StopSignal Stop(StopKind kind, TextSpan at, string details) =>
        new(ProgramStop.Format(kind, _program.Locate(at), details));

    private enum FlowKind
    {
        Normal,
        Break,
        Continue,
        Return,
    }

    private readonly record struct Flow(FlowKind Kind, int Loop)
    {
        public static Flow Normal => new(FlowKind.Normal, -1);

        public static Flow Return => new(FlowKind.Return, -1);
    }

    private sealed class Frame(object?[] locals)
    {
        public object?[] Locals { get; } = locals;

        public object? Result { get; set; }

        public Flow YieldFlow { get; set; } = Flow.Normal;

        public VisitedValues? Visited { get; set; }
    }

    private sealed class StopSignal(string message, string? textIndexPromise = null) : Exception(message)
    {
        public string? TextIndexPromise { get; } = textIndexPromise;
    }

    private sealed class LimitSignal(CoreRunOutcome outcome, string message) : Exception(message)
    {
        public CoreRunOutcome Outcome { get; } = outcome;
    }
}
