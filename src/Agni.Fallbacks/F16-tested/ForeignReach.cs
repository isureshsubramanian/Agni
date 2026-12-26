using Agni.Core;
using Agni.Obligations;

namespace Agni.Fallbacks;

internal sealed class ForeignReach
{
    private readonly Dictionary<string, CoreFunction> _functions;

    public const string DotnetReason = "it calls .NET, directly or through another function, and such a call may change things outside the program";

    public const string ClockReason = "it reads the clock with now(), directly or through another function, so each run may answer differently";

    public const string WebCallReason = "it calls another site with web_get, web_post, web_put or web_delete, directly or through another function, so each run may answer differently";

    public const string FilesReason = "it keeps or removes a file in the files folder with files.keep or files.remove, directly or through another function, so each run may find the folder different";

    public const string WebTestReason = "it runs the web program with test_server(), directly or through another function, and that belongs to 'agni test'";

    public const string SettingsReason = "it reads the machine's settings with read_settings(), directly or through another function, so each machine may answer differently";

    private readonly Dictionary<string, string> _causes = new(StringComparer.Ordinal);

    private readonly CoreProgram _program;

    private readonly DatabaseUse _databases;
    private readonly Dictionary<string, Uses> _direct = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _known = new(StringComparer.Ordinal);

    public ForeignReach(CoreProgram program)
    {
        _program = program;
        _databases = DatabaseUse.Of(program);
        _functions = program.Functions.ToDictionary(static f => f.Name, StringComparer.Ordinal);
    }

    public bool UsesDatabase(string name) => _databases.Uses(name);

    public string Why(string name) => UsesDatabase(name) ? DatabaseUse.NotRun : Reaches(name) ? _causes.GetValueOrDefault(name, DotnetReason) : DotnetReason;

    public bool UsesDatabase(CoreFunction test) => _databases.UsedBy(test);

    public string WhyFromTest(CoreFunction test) => UsesDatabase(test) ? DatabaseUse.NotRun
        : Walk(test.Body) is { } uses && (uses.Cause ?? uses.Calls.Where(Reaches).Select(call => _causes.GetValueOrDefault(call)).FirstOrDefault(static cause => cause is not null)) is { } found ? found : DotnetReason;

    public bool Reaches(string name)
    {
        if (UsesDatabase(name))
        {
            return true;
        }

        if (_known.TryGetValue(name, out bool known))
        {
            return known;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { name };
        var waiting = new Stack<string>();
        waiting.Push(name);
        var found = new Uses();
        bool reaches = Follow(waiting, seen, found);
        _known[name] = reaches;
        if (reaches && found.Cause is { } cause)
        {
            _causes[name] = cause;
        }

        return reaches;
    }

    private bool Follow(Stack<string> waiting, HashSet<string> seen, Uses values)
    {
        while (waiting.Count > 0)
        {
            string next = waiting.Pop();
            if (_known.TryGetValue(next, out bool settled) && settled)
            {
                values.Cause = _causes.GetValueOrDefault(next);
                return true;
            }

            if (!_functions.TryGetValue(next, out CoreFunction? function))
            {
                continue;
            }

            Uses uses = Direct(function);
            if (uses.Foreign)
            {
                values.Cause = uses.Cause;
                return true;
            }

            values.CallsValue |= uses.CallsValue;
            values.Values.AddRange(uses.Values);
            foreach (string call in uses.Calls.Where(seen.Add))
            {
                waiting.Push(call);
            }

            if (values.CallsValue)
            {
                foreach (string made in values.Values.Where(seen.Add))
                {
                    waiting.Push(made);
                }

                values.Values.Clear();
            }
        }

        return false;
    }

    public bool ReachesFromTest(CoreFunction test)
    {
        if (UsesDatabase(test))
        {
            return true;
        }

        Uses uses = Walk(test.Body);
        if (uses.Foreign)
        {
            return true;
        }

        var seen = new HashSet<string>(uses.Calls.Concat(uses.CallsValue ? uses.Values : []), StringComparer.Ordinal);
        return Follow(new Stack<string>(seen), seen, uses);
    }

    private Uses Direct(CoreFunction function)
    {
        if (!_direct.TryGetValue(function.Name, out Uses? found))
        {
            found = function.Parameters.Any(static parameter => CoreWebTests.IsTestType(parameter.Type))
                ? new Uses { Foreign = true, Cause = WebTestReason }
                : Walk(function.EntryChecks.Concat(function.Body));
            _direct[function.Name] = found;
        }

        return found;
    }

    private Uses Walk(IEnumerable<CoreStatement> statements)
    {
        var uses = new Uses();
        var waiting = new Stack<object>();
        PushAll(waiting, statements);
        while (waiting.Count > 0)
        {
            bool reaches = waiting.Pop() switch
            {
                CoreStatement statement => Statement(statement, waiting, uses),
                CoreExpression expression => Expression(expression, waiting, uses),
                _ => true,
            };
            if (reaches)
            {
                uses.Foreign = true;
                break;
            }
        }

        foreach (CoreExpression target in uses.ValueCalls)
        {
            if (BoundValue(target, uses) is CoreFunctionValue made)
            {
                uses.Calls.Add(made.Function);
            }
            else
            {
                uses.CallsValue = true;
            }
        }

        foreach (CoreLocal read in uses.Reads)
        {
            if (uses.Bindings.GetValueOrDefault(read) is CoreFunctionValue made)
            {
                uses.Values.Add(made.Function);
            }
        }

        return uses;
    }

    private static CoreExpression BoundValue(CoreExpression value, Uses uses)
    {
        while (value is CoreRead read && uses.Bindings.TryGetValue(read.Local, out CoreExpression? bound))
        {
            value = bound;
        }

        return value;
    }

    private static void PushAll(Stack<object> waiting, IEnumerable<object> items)
    {
        foreach (object item in items)
        {
            waiting.Push(item);
        }
    }

    private static bool Statement(CoreStatement statement, Stack<object> waiting, Uses uses)
    {
        switch (statement)
        {
            case CoreSet { Local.Kind: CoreLocalKind.Let, Value.Type.Kind: CoreTypeKind.Function } binding:
                uses.Bindings.Add(binding.Local, binding.Value);
                if (binding.Value is CoreFunctionValue made)
                {
                    if (made.Captures is { } captures)
                    {
                        waiting.Push(captures);
                    }
                }
                else
                {
                    waiting.Push(binding.Value);
                }

                return false;
            case CoreSet set:
                waiting.Push(set.Value);
                return false;
            case CoreDo run:
                waiting.Push(run.Value);
                return false;
            case CoreIf choice:
                waiting.Push(choice.Condition);
                PushAll(waiting, choice.Then);
                PushAll(waiting, choice.Else);
                return false;
            case CoreYield item:
                waiting.Push(item.Value);
                return false;
            case CoreSequenceLoop loop:
                waiting.Push(loop.Source);
                PushAll(waiting, loop.Before);
                PushAll(waiting, loop.Body);
                return false;
            case CoreLoop loop:
                PushAll(waiting, loop.Before);
                waiting.Push(loop.Condition);
                PushAll(waiting, loop.Body);
                PushAll(waiting, loop.Next);
                return false;
            case CoreJump jump:
                if (jump.Value is not null)
                {
                    waiting.Push(jump.Value);
                }

                return false;
            case CoreCheck check:
                waiting.Push(check.Condition);
                return false;
            case CoreProof:
                return false;
            default:
                return true;
        }
    }

    private bool Expression(CoreExpression expression, Stack<object> waiting, Uses uses)
    {
        switch (expression)
        {
            case CoreForeignCall or CoreDatabaseCall or CoreDatabaseValue:
                return true;
            case CoreInterfaceCall dispatch:
                uses.Calls.AddRange(_program.InterfaceImplementations.Where(pair =>
                    pair.Key.Interface == dispatch.Interface && pair.Key.Member == dispatch.Member).Select(pair => pair.Value));
                waiting.Push(dispatch.Target);
                PushAll(waiting, dispatch.Arguments);
                return false;
            case CoreCall call:
                uses.Calls.Add(call.Function);
                PushAll(waiting, call.Arguments);
                return false;
            case CorePrimitive
            {
                Operation: CoreOperation.ListSameItems,
                Arguments: [var first, var second, CoreFunctionValue { Captures: null } hash, CoreFunctionValue { Captures: null } equal],
            }:
                uses.Calls.Add(hash.Function);
                uses.Calls.Add(equal.Function);
                waiting.Push(first);
                waiting.Push(second);
                return false;
            case CorePrimitive
            {
                Operation: CoreOperation.TaskStart,
                Arguments: [CoreFunctionValue task],
            }:
                uses.Calls.Add(task.Function);
                if (task.Captures is { } captures)
                {
                    waiting.Push(captures);
                }

                return false;
            case CoreFunctionValue made:
                uses.Values.Add(made.Function);
                if (made.Captures is { } around)
                {
                    waiting.Push(around);
                }

                return false;
            case CorePrimitive { Operation: CoreOperation.CallValue, Arguments: [var target, ..] } indirect:
                uses.ValueCalls.Add(target);
                PushAll(waiting, indirect.Arguments);
                return false;
            case CorePrimitive { Operation: CoreOperation.WebNow }:
                uses.Cause = ClockReason;
                return true;
            case CorePrimitive { Operation: CoreOperation.SettingsValue }:
                uses.Cause = SettingsReason;
                return true;
            case CorePrimitive { Operation: CoreOperation.WebCall }:
                uses.Cause = WebCallReason;
                return true;
            case CorePrimitive { Operation: CoreOperation.FilesKeep or CoreOperation.FilesRemove }:
                uses.Cause = FilesReason;
                return true;
            case CorePrimitive primitive when CoreWebTests.HasEffect(primitive.Operation):
                uses.Cause = WebTestReason;
                return true;
            case CorePrimitive primitive:
                PushAll(waiting, primitive.Arguments);
                return false;
            case CoreChoose choose:
                waiting.Push(choose.Condition);
                waiting.Push(choose.WhenTrue);
                waiting.Push(choose.WhenFalse);
                return false;
            case CoreAwait awaited:
                waiting.Push(awaited.Call);
                return false;
            case CoreConstruct made:
                PushAll(waiting, made.Fields);
                return false;
            case CoreIsCase test:
                waiting.Push(test.Value);
                return false;
            case CoreGetField read:
                waiting.Push(read.Value);
                return false;
            case CoreRead read:
                uses.Reads.Add(read.Local);
                return false;
            case CoreRef reference:
                uses.Reads.Add(reference.Local);
                return false;
            case CoreConstant:
                return false;
            default:
                return true;
        }
    }

    private sealed class Uses
    {
        public bool Foreign { get; set; }

        public string? Cause { get; set; }

        public bool CallsValue { get; set; }

        public List<string> Calls { get; } = [];

        public List<string> Values { get; } = [];

        public Dictionary<CoreLocal, CoreExpression> Bindings { get; } = new(ReferenceEqualityComparer.Instance);

        public HashSet<CoreLocal> Reads { get; } = new(ReferenceEqualityComparer.Instance);

        public List<CoreExpression> ValueCalls { get; } = [];
    }
}
