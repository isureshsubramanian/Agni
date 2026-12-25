using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

public static class CoreSettings
{
    public const string Prefix = "$settings$";

    public const string LineBreak = "\n";

    public static CoreType ProblemsType { get; } = CoreType.ListOf(CoreType.Text);

    public static CoreType ErrorType { get; } = CoreType.Data(CoreTypeKind.Record, SettingsTypes.ErrorName);

    public static bool Has(CoreOperation operation) => operation is >= CoreOperation.SettingsValue and <= CoreOperation.SettingsCase;

    public static int ArgumentCount(CoreOperation operation) => operation is CoreOperation.SettingsProblem or CoreOperation.SettingsCase ? 2 : 1;

    public static string Method(CoreOperation operation) => operation switch
    {
        CoreOperation.SettingsValue => "Value",
        CoreOperation.SettingsProblem => "Problem",
        CoreOperation.SettingsWhole => "ReadWhole",
        CoreOperation.SettingsReal => "ReadReal",
        CoreOperation.SettingsBool => "ReadBool",
        CoreOperation.SettingsByte => "ReadByte",
        CoreOperation.SettingsCase => "ReadCase",
        _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, "This is not a settings step."),
    };

    public static CorePrimitive Lines(CoreExpression problems, TextSpan at) =>
        new(CoreOperation.TextJoin, [problems, new CoreConstant(CoreType.Text, LineBreak, at)], CoreType.Text, at);
}
