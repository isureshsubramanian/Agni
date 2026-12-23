using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Utilities.UnifiedSettings;

namespace Agni.VisualStudio;

internal static class AgniSettings
{
    private const string DotnetSetting = "agni.dotnetPath";

    public static async Task<string> DotnetPathAsync()
    {
        var manager = await AsyncServiceProvider.GlobalProvider.GetServiceAsync(typeof(SVsUnifiedSettingsManager)) as ISettingsManager;
        SettingRetrieval<string>? read = manager?.GetReader().GetValue<string>(DotnetSetting, SettingReadOptions.RequireValidation);
        string chosen = read is { Outcome: SettingRetrievalOutcome.Success, Value: { } value } ? value.Trim().Trim('"') : string.Empty;
        return DotnetProgram.Choose(chosen, Environment.GetEnvironmentVariable("PATH"), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), File.Exists);
    }

    [Guid("e3684f31-344e-42ea-9047-b620fdc7ac25")]
    private interface SVsUnifiedSettingsManager
    {
    }
}
