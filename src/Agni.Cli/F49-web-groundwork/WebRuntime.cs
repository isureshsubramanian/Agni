using System.Globalization;
using Agni.Emit;

namespace Agni.Cli;

internal static class WebRuntime
{
    internal static Task<string?> MissingAsync(TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken) =>
        Task.Run(() => Missing(profile, dotnetRoot, cancellationToken), cancellationToken);

    private static string? Missing(TargetProfile profile, string dotnetRoot, CancellationToken cancellationToken)
    {
        string executable = DotnetHost.Executable(dotnetRoot);
        if (Path.IsPathFullyQualified(executable))
        {
            string host = File.ResolveLinkTarget(executable, returnFinalTarget: true)?.FullName ?? executable;
            if (Path.GetDirectoryName(host) is { } hostFolder
                && (Directory.Exists(Path.Combine(hostFolder, "host", "fxr")) || Directory.Exists(Path.Combine(hostFolder, "packs"))))
            {
                dotnetRoot = hostFolder;
            }
        }

        string shared = Path.Combine(dotnetRoot, "shared", TargetProfile.WebFrameworkName);
        if (Directory.Exists(shared))
        {
            foreach (string folder in Directory.EnumerateDirectories(shared))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (Version.TryParse(Path.GetFileName(folder), out Version? version) && version.Major == profile.Major
                    && File.Exists(Path.Combine(folder, TargetProfile.WebFrameworkName + ".deps.json")))
                {
                    return null;
                }
            }
        }

        string major = profile.Major.ToString(CultureInfo.InvariantCulture);
        return $"The ASP.NET Core {major} run-time ({TargetProfile.WebFrameworkName}) is missing. Install the ASP.NET Core {major} Runtime to run web programs.";
    }
}
