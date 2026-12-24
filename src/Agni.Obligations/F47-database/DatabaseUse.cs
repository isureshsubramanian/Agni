using System.Runtime.CompilerServices;
using Agni.Core;

namespace Agni.Obligations;

public sealed class DatabaseUse
{
    public const string NotRun = "it uses a database, directly or through another function, and running it could change stored data";

    private static readonly ConditionalWeakTable<CoreProgram, DatabaseUse> Known = new();

    private readonly CoreProgram program;

    private readonly HashSet<string> uses = new(StringComparer.Ordinal);

    private DatabaseUse(CoreProgram program)
    {
        this.program = program;
        var callers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        foreach (CoreFunction function in program.Functions)
        {
            if (TouchesDatabase(function) && uses.Add(function.Name))
            {
                pending.Push(function.Name);
            }

            foreach (string callee in Callees(function))
            {
                if (!callers.TryGetValue(callee, out List<string>? known))
                {
                    known = [];
                    callers.Add(callee, known);
                }

                known.Add(function.Name);
            }
        }

        while (pending.TryPop(out string? next))
        {
            foreach (string caller in callers.GetValueOrDefault(next) ?? [])
            {
                if (uses.Add(caller))
                {
                    pending.Push(caller);
                }
            }
        }
    }

    public static DatabaseUse Of(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return Known.GetValue(program, static p => new DatabaseUse(p));
    }

    public bool Uses(string function) => uses.Contains(function);

    public bool UsedBy(CoreFunction test)
    {
        ArgumentNullException.ThrowIfNull(test);
        return TouchesDatabase(test) || Callees(test).Any(uses.Contains);
    }

    internal static IReadOnlyList<CoreExpression> Parts(CoreDatabaseCall call) =>
        [.. new[] { call.Database, call.Values, call.Most }.OfType<CoreExpression>()];

    internal static bool ReadsRows(CoreLoop loop) =>
        loop is { Counter: { } counter, Quantifier: null, Next: [CoreSet { Value: CorePrimitive { IsLoopIncrement: true } } step] } && step.Local.Index == counter.Counter.Index
        && Direct(loop.Body).Any(static e => e is CoreDatabaseValue { Part: CoreDatabasePart.Value or CoreDatabasePart.IsNone });

    private static IEnumerable<CoreExpression> Direct(IReadOnlyList<CoreStatement> statements) =>
        statements.SelectMany(static s => s switch
        {
            CoreIf choice => CoreWalk.Within(choice.Condition).Concat(Direct(choice.Then)).Concat(Direct(choice.Else)),
            CoreLoop or CoreSequenceLoop => [],
            _ => CoreWalk.Expressions([s]),
        });

    private static IEnumerable<CoreExpression> Expressions(CoreFunction function) =>
        CoreWalk.Expressions(function.EntryChecks.Concat(function.Body).Concat(function.SequenceEntryChecks).Concat(function.CallbackChecks));

    private bool TouchesDatabase(CoreFunction function) =>
        function.Parameters.Concat(function.Locals).Any(l => Holds(l.Type, [])) || Holds(function.ReturnType, [])
        || Expressions(function).Any(static e => e is CoreDatabaseCall or CoreDatabaseValue);

    private IEnumerable<string> Callees(CoreFunction function) =>
        Expressions(function).SelectMany(e => CoreWalk.Callees(program, e).Concat(e is CoreFunctionValue made ? [made.Function] : []))
            .Concat(function.Promises.Concat(function.InheritedPromises).Select(static p => p.Helper))
            .Distinct(StringComparer.Ordinal);

    private bool Holds(CoreType type, HashSet<string> seen) => type.Kind switch
    {
        CoreTypeKind.Database or CoreTypeKind.DatabaseOpening or CoreTypeKind.DatabaseAnswer or CoreTypeKind.DatabaseValues => true,
        CoreTypeKind.Record or CoreTypeKind.Choice when seen.Add(type.Name) =>
            type.Arguments.Any(a => Holds(a, seen))
            || program.FindDataType(type.Name)?.Cases.SelectMany(static c => c.Fields).Any(f => Holds(f.Type, seen)) == true,
        _ => type.Arguments.Any(a => Holds(a, seen)),
    };
}
