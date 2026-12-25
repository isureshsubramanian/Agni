namespace Agni.Core;

public static class CoreFileRoutes
{
    public const string NotInterpreted = "The reference interpreter does not touch the files folder; it computes links and checks values, and the compiled program keeps and removes files.";

    public static CoreType PartsType { get; } = CoreType.ListOf(CoreType.Text);

    public static bool Has(CoreOperation operation) => operation is >= CoreOperation.SiteLink and <= CoreOperation.FilesRead;

    public static bool CanStop(CoreOperation operation) => operation is CoreOperation.SiteLink or CoreOperation.FilesKeep or CoreOperation.FilesRemove;

    public static bool HasEffect(CoreOperation operation) => operation is CoreOperation.FilesKeep or CoreOperation.FilesRemove;

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        CoreOperation.SiteLink => 3,
        CoreOperation.FilesKeep => 2,
        _ => 1,
    };
}
