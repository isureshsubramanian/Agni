using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

public static class BuiltInRules
{
    public const string Secret = "$" + WebValueTypes.SecretName;

    private const char Mark = '$';

    private const string RuleSuffix = "$rule";

    public static bool IsBuiltIn(string range)
    {
        ArgumentNullException.ThrowIfNull(range);
        return range.StartsWith(Mark) && !range.StartsWith(PackageContractModule.ModuleMark, StringComparison.Ordinal);
    }

    public static string Shown(string range)
    {
        ArgumentNullException.ThrowIfNull(range);
        return range.TrimStart(Mark);
    }

    public static string RuleOf(string type) =>
        type == WebValueTypes.SecretName ? "it is any text" : "it is " + WebValueChecks.Wanted(type);

    internal static string? NameOf(AgniType type) => type.Kind is TypeKind.CheckedText or TypeKind.Secret ? Mark + type.Name : null;

    internal static CoreProgram AddTo(CoreProgram program)
    {
        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (CoreLocal parameter in program.Functions.Concat(program.Lemmas).SelectMany(static function => function.Parameters))
        {
            Collect(parameter.RangeType, parameter.RangeShape, used);
        }

        foreach (CoreField field in program.DataTypes.SelectMany(static data => data.Cases).SelectMany(static made => made.Fields))
        {
            Collect(field.RangeType, field.RangeShape, used);
        }

        return used.Count == 0
            ? program
            : program with
            {
                Functions = [.. program.Functions, .. used.Select(Helper)],
                RangeTypes = [.. program.RangeTypes, .. used.Select(static name => new CoreRangeType(name, CoreType.Text, HelperName(name), RuleOf(Shown(name)), IsPublic: false, default))],
            };
    }

    private static void Collect(string? range, CoreRangeShape? shape, SortedSet<string> used)
    {
        if (range is not null && IsBuiltIn(range))
        {
            used.Add(range);
        }

        if (shape is null)
        {
            return;
        }

        foreach (CoreRangeShape? argument in shape.Arguments)
        {
            Collect(argument?.Range, argument, used);
        }
    }

    private static string HelperName(string range) => CoreDataNames.FitsPrefix + range + RuleSuffix;

    private static CoreFunction Helper(string range)
    {
        var value = new CoreLocal(0, "value", CoreType.Text, CoreLocalKind.Parameter, default);
        var read = new CoreRead(value, default);
        var yes = new CoreConstant(CoreType.Bool, true, default);
        string type = Shown(range);
        CoreExpression fits = range == Secret
            ? yes
            : new CorePrimitive(CoreOperation.WebValueFits, [read, new CoreConstant(CoreType.Text, type, default)], CoreType.Bool, default);
        foreach (string sample in WebValueSamples.Of(type))
        {
            var same = new CorePrimitive(CoreOperation.Equal, [read, new CoreConstant(CoreType.Text, sample, default)], CoreType.Bool, default);
            fits = new CoreChoose(same, yes, fits, default);
        }

        return new CoreFunction(
            HelperName(range),
            CoreFunctionKind.Function,
            IsPublic: false,
            [value],
            CoreType.Bool,
            [value],
            [new CoreJump(CoreJumpKind.Return, null, fits, default)],
            default,
            default);
    }
}
