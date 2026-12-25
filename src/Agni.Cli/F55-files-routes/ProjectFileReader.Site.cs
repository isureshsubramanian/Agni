using Agni.Emit;

namespace Agni.Cli;

public static partial class ProjectFileReader
{
    private static TargetProfile SiteOf(string path, TargetProfile profile) =>
        Path.GetDirectoryName(Path.GetFullPath(path)) is { Length: > 0 } folder ? profile.WithSiteFolder(folder) : profile;
}
