using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Obligations;

namespace Agni.Fallbacks;

internal sealed class JsonNeeds
{
    private static readonly ConditionalWeakTable<CoreProgram, JsonNeeds> Known = [];

    private readonly CoreProgram _program;
    private readonly HashSet<string> _without;
    private readonly HashSet<string> _with;

    private JsonNeeds(CoreProgram program)
    {
        _program = program;
        _without = Finite(json: false);
        _with = Finite(json: true);
    }

    public static JsonNeeds Of(CoreProgram program) => Known.GetValue(program, static p => new JsonNeeds(p));

    public bool NeedsError(CoreType type) => !IsFinite(type, _without) && IsFinite(type, _with);

    public bool NeedsError(CoreCase made) => made.Fields.Any(f => NeedsError(f.Type));

    public bool CanHoldError(CoreType type) => CanHoldError(type, new HashSet<string>(StringComparer.Ordinal));

    public bool HasOnlyEmptyLists(CoreType type) => HasOnlyEmptyLists(type, new HashSet<string>(StringComparer.Ordinal));

    private bool HasOnlyEmptyLists(CoreType type, HashSet<string> seen) =>
        type.Arguments.Any(a => (type.Kind is CoreTypeKind.List or CoreTypeKind.Set or CoreTypeKind.Map && NeedsError(a)) || HasOnlyEmptyLists(a, seen))
        || InputShapes.ConcreteTypes(type, _program).Any(one => one.IsData && seen.Add(one.Name) && _program.FindDataType(one.Name) is { } data
            && data.Origin != CoreDataOrigin.Json && data.Cases.SelectMany(static c => c.Fields).Any(f => HasOnlyEmptyLists(f.Type, seen)));

    private bool CanHoldError(CoreType type, HashSet<string> seen) =>
        type.Arguments.Any(a => CanHoldError(a, seen))
        || InputShapes.ConcreteTypes(type, _program).Any(one => one.IsData && seen.Add(one.Name) && _program.FindDataType(one.Name) is { } data
            && (data.Origin == CoreDataOrigin.Json || data.Cases.SelectMany(static c => c.Fields).Any(f => CanHoldError(f.Type, seen))));

    private HashSet<string> Finite(bool json)
    {
        var finite = new HashSet<string>(StringComparer.Ordinal);
        bool changed = true;
        while (changed)
        {
            changed = false;
            foreach (CoreDataType data in _program.DataTypes.Where(d => !finite.Contains(d.Name)))
            {
                if (data.Origin == CoreDataOrigin.Json ? json : data.Cases.Any(made => made.Fields.All(f => IsFinite(f.Type, finite))))
                {
                    changed |= finite.Add(data.Name);
                }
            }
        }

        return finite;
    }

    private bool IsFinite(CoreType type, HashSet<string> finite) =>
        type.Kind == CoreTypeKind.Interface || type.LimitExample is not null
            ? InputShapes.ConcreteTypes(type, _program).Any(one => IsFinite(one, finite))
            : !type.IsData || finite.Contains(type.Name);
}
