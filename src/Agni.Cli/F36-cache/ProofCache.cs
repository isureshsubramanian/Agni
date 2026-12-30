using Agni.Cache;
using Agni.Diagnostics;

namespace Agni.Cli;

public static class ProofCache
{
    public const string Option = "--no-cache";

    public const string ReleaseOption = "--release";

    public const string BuildServerVariable = "CI";

    public static readonly OptionInfo NoCache = new(Option, null, "neither read nor write the proof cache (.agni/cache) in this run");

    public static string NotApplicable(string command) =>
        $"{DiagnosticCodes.NoCacheNotApplicable.Code}: 'agni {command}' keeps no proof cache, so {Option} does not apply. Only agni check, agni verify and agni build use the cache.";

    public static string FolderFor(string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(sourcePath);
        string? project = ProjectFileReader.Find(sourcePath);
        string root = Path.GetDirectoryName(project ?? Path.GetFullPath(sourcePath)) ?? Path.GetFullPath(".");
        return Path.Combine(root, ".agni", "cache");
    }

    public static bool IsOff(bool noCache, bool release, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return noCache || release || environment(BuildServerVariable) is not null;
    }

    public static FolderCertificateStore? Open(CommandLineInput input, string sourcePath) =>
        Open(input, sourcePath, Environment.GetEnvironmentVariable);

    public static FolderCertificateStore? Open(CommandLineInput input, string sourcePath, Func<string, string?> environment)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (IsOff(input.Options.ContainsKey(Option), input.Options.ContainsKey(ReleaseOption), environment))
        {
            return null;
        }

        try
        {
            string folder = FolderFor(sourcePath);
            return FilePaths.IsLink(folder) || FilePaths.IsLink(Path.GetDirectoryName(folder)!) ? null : new FolderCertificateStore(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            return null;
        }
    }

    public static void Close(FolderCertificateStore? store) =>
        store?.Trim(FolderCertificateStore.DefaultMaxBytes);
}
