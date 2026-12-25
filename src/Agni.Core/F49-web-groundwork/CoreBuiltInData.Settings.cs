using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreBuiltInData
{
    private static CoreDataType DescribeSettingsError() =>
        new(
            SettingsTypes.ErrorName,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(SettingsTypes.ErrorName, 0, [new CoreField(SettingsTypes.ProblemsField, CoreSettings.ProblemsType)])],
            default)
        { Origin = CoreDataOrigin.Settings };
}
