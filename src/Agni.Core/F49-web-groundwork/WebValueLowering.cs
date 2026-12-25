using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal static class WebValueLowering
{
    public static CorePrimitive Fits(CoreExpression text, AgniType type, TextSpan at) =>
        new(CoreOperation.WebValueFits, [text, new CoreConstant(CoreType.Text, type.Name, at)], CoreType.Bool, at);

    public static CoreCheck EntryCheck(AgniType type, CoreLocal local, TextSpan at) =>
        Check(type, Fits(new CoreRead(local, at), type, at), at);

    public static CoreCheck NestedCheck(AgniType type, CoreLocal firstBroken, TextSpan at) =>
        Check(
            type,
            new CorePrimitive(CoreOperation.NotEqual, [new CoreRead(firstBroken, at), new CoreConstant(CoreType.Text, BuiltInRules.NameOf(type)!, at)], CoreType.Bool, at),
            at);

    private static CoreCheck Check(AgniType type, CoreExpression fits, TextSpan at) =>
        new(CoreCheckKind.RangeRule, fits, BuiltInRules.RuleOf(type.Name), at)
        {
            Promiser = type.Name,
        };

    public static AgniType? Checked(AgniType type) => type.Kind == TypeKind.CheckedText ? type : null;

    public static string DatabaseFieldType(AgniType type, CoreNames names) =>
        WebValueTypes.IsDayOrMoment(type) ? type.Name : names.TypeOf(type).Name;
}
