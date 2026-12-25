using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed class SettingsReader
{
    private readonly CoreNames _names;
    private readonly string _name;
    private readonly List<CoreLocal> _locals = [];

    private SettingsReader(CoreNames names, string name)
    {
        _names = names;
        _name = name;
    }

    public static string Make(AgniType type, CoreNames names, List<CoreFunction> into)
    {
        string name = CoreSettings.Prefix + "read$" + CoreBuiltInData.KeyOf(type, names);
        if (!into.Exists(function => string.Equals(function.Name, name, StringComparison.Ordinal)))
        {
            into.Add(new SettingsReader(names, name).Build(type));
        }

        return name;
    }

    private CoreFunction Build(AgniType type)
    {
        CoreType result = CoreBuiltInData.ResultOf(type, BuiltInTypes.SettingsError, _names);
        CaseSymbol made = type.Data!.Cases[0];
        CoreLocal problems = Add("problems", CoreSettings.ProblemsType);
        var body = new List<CoreStatement> { Set(problems, Do(CoreOperation.ListMake, CoreSettings.ProblemsType)) };
        var values = new List<CoreExpression>();
        foreach (FieldSymbol field in made.Fields)
        {
            values.Add(Get(ReadField(field, problems, body)));
        }

        CoreExpression none = Do(CoreOperation.Equal, CoreType.Bool, Do(CoreOperation.ListLength, CoreType.IntType, Get(problems)), Whole(0));
        var record = new CoreConstruct(_names.TypeOf(type), made.Name, values, default);
        body.Add(new CoreIf(none, [Return(new CoreConstruct(result, BuiltInTypes.Ok, [record], default))], [], default));
        var failure = new CoreConstruct(CoreSettings.ErrorType, SettingsTypes.ErrorName, [Get(problems)], default);
        body.Add(Return(new CoreConstruct(result, BuiltInTypes.Err, [failure], default)));
        return new CoreFunction(_name, CoreFunctionKind.Function, false, [], result, _locals, body, default, default);
    }

    private CoreLocal ReadField(FieldSymbol field, CoreLocal problems, List<CoreStatement> body)
    {
        bool optional = field.Type.Kind == TypeKind.Option;
        AgniType inner = optional ? field.Type.Element! : field.Type;
        string setting = SettingsTypes.SettingName(field.Name);
        string kind = KindOf(inner);
        string start = SettingsKinds.Line(setting, Wanted(inner, kind), string.Empty);
        CoreLocal kept = Add(field.Name, _names.TypeOf(field.Type));
        CoreLocal raw = Add("raw", CoreType.Text);
        CoreLocal wrong = Add("wrong", CoreType.Text);
        CoreLocal held = Add("held", _names.TypeOf(inner));
        body.Add(Set(kept, Placeholder(field.Type)));
        body.Add(Set(held, Placeholder(inner)));
        body.Add(Set(raw, Do(CoreOperation.SettingsValue, CoreType.Text, Text(setting))));
        CoreExpression stored = optional ? new CoreConstruct(_names.TypeOf(field.Type), BuiltInTypes.Some, [Get(held)], default) : Get(held);
        List<CoreStatement> good = Convert(inner, kind, raw, held);
        good.AddRange(Rules(inner, held, [Set(kept, stored)], problems, start));
        List<CoreStatement> check =
        [
            Set(wrong, Do(CoreOperation.SettingsProblem, CoreType.Text, Get(raw), Text(kind))),
            new CoreIf(IsEmpty(wrong), good, [Push(problems, Do(CoreOperation.Concat, CoreType.Text, Text(start), Get(wrong)))], default),
        ];
        body.AddRange(optional ? [new CoreIf(IsEmpty(raw), [], check, default)] : check);
        return kept;
    }

    private List<CoreStatement> Convert(AgniType inner, string kind, CoreLocal raw, CoreLocal held)
    {
        AgniType plain = inner.Plain;
        CoreOperation? step = plain.Kind switch
        {
            TypeKind.IntType => CoreOperation.SettingsWhole,
            TypeKind.FloatType => CoreOperation.SettingsReal,
            TypeKind.Bool => CoreOperation.SettingsBool,
            TypeKind.Byte => CoreOperation.SettingsByte,
            _ => null,
        };
        if (step is { } read)
        {
            return [Set(held, Do(read, held.Type, Get(raw)))];
        }

        if (plain.Kind != TypeKind.Choice)
        {
            return [Set(held, Get(raw))];
        }

        CoreLocal index = Add("index", CoreType.IntType);
        var steps = new List<CoreStatement> { Set(index, Do(CoreOperation.SettingsCase, CoreType.IntType, Get(raw), Text(kind))) };
        foreach (CaseSymbol made in plain.Data!.Cases)
        {
            var value = new CoreConstruct(held.Type, made.Name, [], default);
            steps.Add(new CoreIf(Do(CoreOperation.Equal, CoreType.Bool, Get(index), Whole(made.Index)), [Set(held, value)], [], default));
        }

        return steps;
    }

    private List<CoreStatement> Rules(AgniType inner, CoreLocal held, List<CoreStatement> keep, CoreLocal problems, string start)
    {
        List<CoreStatement> steps = keep;
        if (inner.Range is not { } range)
        {
            return steps;
        }

        foreach (RangeTypeSymbol rule in range.Chain.Reverse())
        {
            var fits = new CoreCall(_names.Rule(rule), [Get(held)], CoreType.Bool, default);
            steps = [new CoreIf(fits, steps, [Push(problems, Text(start + SettingsKinds.RuleBroken))], default)];
        }

        return steps;
    }

    private static string KindOf(AgniType inner)
    {
        AgniType plain = inner.Plain;
        return plain.Kind switch
        {
            TypeKind.IntType => SettingsKinds.Whole,
            TypeKind.FloatType => SettingsKinds.Real,
            TypeKind.Bool => SettingsKinds.Bool,
            TypeKind.Byte => SettingsKinds.Byte,
            TypeKind.Secret => SettingsKinds.Secret,
            TypeKind.CheckedText => plain.Name,
            TypeKind.Choice => SettingsKinds.Choice(plain.Data!.Cases.Select(static c => c.Name)),
            _ => SettingsKinds.Text,
        };
    }

    private static string Wanted(AgniType inner, string kind)
    {
        string plain = SettingsKinds.Wanted(kind);
        if (inner.Range is { } range)
        {
            string rules = string.Join(" and ", range.Chain.Select(JsonRuleMessage.For));
            return Named(inner.Name) + ", " + plain + " that " + rules;
        }

        return inner.Kind switch
        {
            TypeKind.Secret => Named(inner.Name),
            TypeKind.CheckedText or TypeKind.Choice => Named(inner.Name) + ", " + plain,
            _ => plain,
        };
    }

    private static string Named(string name) => ("AEIOU".Contains(name[0], StringComparison.Ordinal) ? "an " : "a ") + name;

    private CoreExpression Placeholder(AgniType type)
    {
        CoreType core = _names.TypeOf(type);
        return type.Kind switch
        {
            TypeKind.Option => new CoreConstruct(core, BuiltInTypes.None, [], default),
            TypeKind.Choice => new CoreConstruct(core, type.Data!.Cases[0].Name, [], default),
            TypeKind.Range => Placeholder(type.Base!),
            TypeKind.IntType => Whole(0),
            TypeKind.FloatType => new CoreConstant(core, 0.0, default),
            TypeKind.Bool => new CoreConstant(core, false, default),
            TypeKind.Byte => new CoreConstant(core, (byte)0, default),
            _ => Text(string.Empty),
        };
    }

    private CoreLocal Add(string hint, CoreType type)
    {
        var made = new CoreLocal(_locals.Count, hint, type, CoreLocalKind.Var, default);
        _locals.Add(made);
        return made;
    }

    private static CoreRead Get(CoreLocal local) => new(local, default(TextSpan));

    private static CoreSet Set(CoreLocal local, CoreExpression value) => new(local, value, default);

    private static CoreJump Return(CoreExpression value) => new(CoreJumpKind.Return, null, value, default);

    private static CoreConstant Text(string value) => new(CoreType.Text, value, default);

    private static CoreConstant Whole(long value) => new(CoreType.IntType, value, default);

    private static CorePrimitive Do(CoreOperation operation, CoreType type, params CoreExpression[] arguments) => new(operation, arguments, type, default);

    private static CorePrimitive IsEmpty(CoreLocal text) =>
        Do(CoreOperation.Equal, CoreType.Bool, Do(CoreOperation.TextLength, CoreType.IntType, Get(text)), Whole(0));

    private static CoreSet Push(CoreLocal problems, CoreExpression line) =>
        Set(problems, Do(CoreOperation.ListPush, CoreSettings.ProblemsType, Get(problems), line));
}
