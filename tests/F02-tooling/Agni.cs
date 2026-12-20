using Agni.TestRunner;

namespace Agni.Tests.Tooling;

internal static class Agni
{
    public static string Program
    {
        get
        {
            string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string configuration = Path.GetFileName(here);
            string bin = Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;
            return Path.Combine(bin, "Agni.Cli", configuration, "agni.dll");
        }
    }

    public static Task<ProcessResult> RunAsync(CancellationToken cancellationToken, params string[] arguments) =>
        ProcessRun.RunAsync(ProcessRun.DotnetPath(), [Program, .. arguments], Path.GetDirectoryName(Program)!, environment: null, cancellationToken);
}
