using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

internal sealed class EntryChecks
{
    private readonly Dictionary<string, string> _helpers = new(StringComparer.Ordinal);
    private readonly List<CoreFunction> _into;

    public EntryChecks(List<CoreFunction> into)
    {
        _into = into;
    }

    public static bool HoldsRange(AgniType type) => Holds(type, new HashSet<string>(StringComparer.Ordinal));

    public static IReadOnlyList<RangeTypeSymbol> RangesIn(AgniType type)
    {
        var found = new List<RangeTypeSymbol>();
        Collect(type, new HashSet<string>(StringComparer.Ordinal), found);
        return found;
    }

    public string HelperFor(AgniType type)
    {
        string key = CoreBuiltInData.KeyOf(type);
        if (_helpers.TryGetValue(key, out string? name))
        {
            return name;
        }

        name = CoreDataNames.FitsPrefix + key;
        _helpers.Add(key, name);
        _into.Add(Build(type, name));
        return name;
    }

    private static bool Holds(AgniType type, HashSet<string> seen) => type.Kind switch
    {
        TypeKind.Range => true,
        TypeKind.Option or TypeKind.List or TypeKind.Set => Holds(type.Element!, seen),
        TypeKind.Result => Holds(type.Element!, seen) || Holds(type.Failure!, seen),
        TypeKind.Map => Holds(type.Key!, seen) || Holds(type.Element!, seen),
        TypeKind.Record or TypeKind.Choice when type.Data is { } data =>
            seen.Add(data.Name) && data.Cases.SelectMany(static c => c.Fields).Any(f => Holds(f.Type, seen)),
        _ => false,
    };

    private static void Collect(AgniType type, HashSet<string> seen, List<RangeTypeSymbol> found)
    {
        switch (type.Kind)
        {
            case TypeKind.Range when type.Range is { } range:
                foreach (RangeTypeSymbol step in range.Chain.Where(s => !found.Contains(s)))
                {
                    found.Add(step);
                }

                break;
            case TypeKind.Option or TypeKind.List or TypeKind.Set:
                Collect(type.Element!, seen, found);
                break;
            case TypeKind.Result:
                Collect(type.Element!, seen, found);
                Collect(type.Failure!, seen, found);
                break;
            case TypeKind.Map:
                Collect(type.Key!, seen, found);
                Collect(type.Element!, seen, found);
                break;
            case TypeKind.Record or TypeKind.Choice when type.Data is { } data && seen.Add(data.Name):
                foreach (FieldSymbol field in data.Cases.SelectMany(static c => c.Fields))
                {
                    Collect(field.Type, seen, found);
                }

                break;
            default:
                break;
        }
    }

    private CoreFunction Build(AgniType type, string name)
    {
        TextSpan at = default;
        var value = new CoreLocal(0, "value", CoreLowering.TypeOf(type), CoreLocalKind.Parameter, at);
        var locals = new List<CoreLocal> { value };
        var body = new List<CoreStatement>();
        switch (type.Kind)
        {
            case TypeKind.List or TypeKind.Set or TypeKind.Map:
                CoreType walked = type.Kind == TypeKind.List ? value.Type : CoreType.ListOf(CoreLowering.TypeOf(type.Kind == TypeKind.Map ? type.Key! : type.Element!));
                CoreExpression items = type.Kind switch
                {
                    TypeKind.Map => new CorePrimitive(CoreOperation.MapKeys, [new CoreRead(value, at)], walked, at),
                    TypeKind.Set => new CorePrimitive(CoreOperation.SetItems, [new CoreRead(value, at)], walked, at),
                    _ => new CoreRead(value, at),
                };
                CoreLocal list = Add(locals, "items", walked, CoreLocalKind.Var);
                CoreLocal index = Add(locals, "index", CoreType.IntType, CoreLocalKind.Var);
                CoreLocal count = Add(locals, "count", CoreType.IntType, CoreLocalKind.Var);
                var current = new CorePrimitive(CoreOperation.ListGet, [new CoreRead(list, at), new CoreRead(index, at)], walked.Arguments[0], at);
                var each = new List<CoreStatement>();
                if (type.Kind == TypeKind.Map)
                {
                    Visit(type.Key!, current, each, locals);
                    CoreType entry = CoreLowering.TypeOf(type.Element!);
                    var found = new CorePrimitive(CoreOperation.MapGet, [new CoreRead(value, at), current], CoreBuiltInData.OptionOf(type.Element!), at);
                    Visit(type.Element!, new CoreGetField(found, BuiltInTypes.Some, 0, entry, at), each, locals);
                }
                else
                {
                    Visit(type.Element!, current, each, locals);
                }

                body.Add(new CoreSet(list, items, at));
                body.Add(new CoreSet(index, new CoreConstant(CoreType.IntType, 0L, at), at));
                body.Add(new CoreSet(count, new CorePrimitive(CoreOperation.ListLength, [new CoreRead(list, at)], CoreType.IntType, at), at));
                body.Add(new CoreLoop(
                    0,
                    [],
                    new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(count, at)], CoreType.Bool, at),
                    each,
                    [new CoreSet(index, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at), at)],
                    at));
                break;
            case TypeKind.Record or TypeKind.Choice when type.Data is { } data:
                foreach (CaseSymbol made in data.Cases)
                {
                    var fields = new List<CoreStatement>();
                    foreach (FieldSymbol field in made.Fields)
                    {
                        Visit(field.Type, new CoreGetField(new CoreRead(value, at), made.Name, field.Index, CoreLowering.TypeOf(field.Type), at), fields, locals);
                    }

                    if (fields.Count > 0 && data.IsChoice)
                    {
                        body.Add(new CoreIf(new CoreIsCase(new CoreRead(value, at), made.Name, at), fields, [], at));
                    }
                    else
                    {
                        body.AddRange(fields);
                    }
                }

                break;
            default:
                Visit(type, new CoreRead(value, at), body, locals, inline: true);
                break;
        }

        body.Add(new CoreJump(CoreJumpKind.Return, null, Fine(at), at));
        return new CoreFunction(name, CoreFunctionKind.Function, IsPublic: false, [value], CoreType.Text, locals, body, at, at);
    }

    private void Visit(AgniType type, CoreExpression value, List<CoreStatement> into, List<CoreLocal> locals, bool inline = false)
    {
        TextSpan at = default;
        if (!HoldsRange(type))
        {
            return;
        }

        switch (type.Kind)
        {
            case TypeKind.Range when type.Range is { } range:
                foreach (RangeTypeSymbol step in range.Chain)
                {
                    into.Add(new CoreIf(
                        new CorePrimitive(CoreOperation.Not, [new CoreCall(step.Helper, [value], CoreType.Bool, at)], CoreType.Bool, at),
                        [new CoreJump(CoreJumpKind.Return, null, new CoreConstant(CoreType.Text, step.Name, at), at)],
                        [],
                        at));
                }

                break;
            case TypeKind.Option:
            {
                var inside = new List<CoreStatement>();
                Visit(type.Element!, new CoreGetField(value, BuiltInTypes.Some, 0, CoreLowering.TypeOf(type.Element!), at), inside, locals);
                into.Add(new CoreIf(new CoreIsCase(value, BuiltInTypes.Some, at), inside, [], at));
                break;
            }

            case TypeKind.Result:
            {
                var ok = new List<CoreStatement>();
                if (type.Element!.Kind != TypeKind.Nothing)
                {
                    Visit(type.Element!, new CoreGetField(value, BuiltInTypes.Ok, 0, CoreLowering.TypeOf(type.Element!), at), ok, locals);
                }

                var err = new List<CoreStatement>();
                Visit(type.Failure!, new CoreGetField(value, BuiltInTypes.Err, 0, CoreLowering.TypeOf(type.Failure!), at), err, locals);
                into.Add(new CoreIf(new CoreIsCase(value, BuiltInTypes.Ok, at), ok, err, at));
                break;
            }

            default:
                if (inline)
                {
                    throw new InvalidOperationException("The entry check cannot walk the type " + type.Name + ".");
                }

                CoreLocal held = Add(locals, "$t" + locals.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), CoreType.Text, CoreLocalKind.Temporary);
                into.Add(new CoreSet(held, new CoreCall(HelperFor(type), [value], CoreType.Text, at), at));
                into.Add(new CoreIf(
                    new CorePrimitive(CoreOperation.NotEqual, [new CoreRead(held, at), Fine(at)], CoreType.Bool, at),
                    [new CoreJump(CoreJumpKind.Return, null, new CoreRead(held, at), at)],
                    [],
                    at));
                break;
        }
    }

    private static CoreLocal Add(List<CoreLocal> locals, string name, CoreType type, CoreLocalKind kind)
    {
        var local = new CoreLocal(locals.Count, name, type, kind, default);
        locals.Add(local);
        return local;
    }

    private static CoreConstant Fine(TextSpan at) => new(CoreType.Text, string.Empty, at);
}
