using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private static object ApplySettings(CoreOperation operation, object?[] a) => operation switch
    {
        CoreOperation.SettingsValue => SettingsSteps.Value((string)a[0]!),
        CoreOperation.SettingsProblem => SettingsSteps.Problem((string)a[0]!, (string)a[1]!),
        CoreOperation.SettingsWhole => SettingsSteps.ReadWhole((string)a[0]!),
        CoreOperation.SettingsReal => SettingsSteps.ReadReal((string)a[0]!),
        CoreOperation.SettingsBool => SettingsSteps.ReadBool((string)a[0]!),
        CoreOperation.SettingsByte => SettingsSteps.ReadByte((string)a[0]!),
        _ => SettingsSteps.ReadCase((string)a[0]!, (string)a[1]!),
    };
}
