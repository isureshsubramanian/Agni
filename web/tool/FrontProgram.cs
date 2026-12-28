using Agni.Cli;

namespace AgniWeb.Tool;

internal static class FrontProgram
{
    public static readonly string FileName = OperatingSystem.IsWindows() ? "agniweb-front.exe" : "agniweb-front";

    private static readonly string[] Packed = ["agniweb-front.dll", "AgniWeb.Core.dll", "Agni.Watch.dll"];

    public static async Task<string> MakeAsync(DotnetSdk sdk, string folder, CancellationToken cancellationToken)
    {
        string home = Directory.CreateDirectory(Path.Combine(folder, "home")).FullName;
        string temporary = Directory.CreateDirectory(Path.Combine(folder, "tmp")).FullName;
        Dictionary<string, string> environment = NativeTools.CleanEnvironment(home, temporary);
        foreach (string name in new[] { "NUGET_PACKAGES", "NUGET_HTTP_CACHE_PATH", "NUGET_PLUGINS_CACHE_PATH", "UseSharedCompilation", "DOTNET_CLI_USE_MSBUILD_SERVER" })
        {
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } value)
            {
                environment[name] = value;
            }
        }

        if (await NativeTools.MissingAsync(folder, environment, cancellationToken).ConfigureAwait(false) is { } missing)
        {
            throw new NotBuiltException(missing.Replace("agni build", "agniweb build", StringComparison.Ordinal));
        }

        await UnpackAsync(Directory.CreateDirectory(Path.Combine(folder, "in")).FullName, cancellationToken).ConfigureAwait(false);
        foreach ((string name, string text) in FrontProject.Files(NativeTools.ThisSystem, sdk.Version))
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), text, cancellationToken).ConfigureAwait(false);
        }

        (int exit, string output) = await NativeTools.RunAsync(sdk.Dotnet,
            ["publish", FrontProject.FileName, "-c", "Release", "-o", "out", "-nologo", "-noAutoResponse", "-nodeReuse:false", "-m:1", "-tl:off", "-v:minimal", "-clp:NoSummary;ForceNoAlign"],
            folder, environment, cancellationToken).ConfigureAwait(false);
        if (BuildOutput.Problem(exit, output) is { } problem)
        {
            throw new NotBuiltException(problem);
        }

        string compilerInput = Path.Combine(folder, "obj", "Release", DotnetSdk.Moniker, NativeTools.ThisSystem, "native", "agniweb-front.ilc.rsp");
        string[] used = File.Exists(compilerInput) ? await File.ReadAllLinesAsync(compilerInput, cancellationToken).ConfigureAwait(false) : [];
        if (sdk.UsedProblem(used) is { } other)
        {
            throw new NotBuiltException(other);
        }

        string built = Path.Combine(folder, "out", FileName);
        (int answer, _) = await NativeTools.RunAsync(built, [], folder, environment, cancellationToken).ConfigureAwait(false);
        return answer == 2 ? built : throw new NotBuiltException("The front program was made, but it does not start on this computer.");
    }

    private static async Task UnpackAsync(string folder, CancellationToken cancellationToken)
    {
        foreach (string name in Packed)
        {
            await using Stream packed = typeof(FrontProgram).Assembly.GetManifestResourceStream(name) ?? throw new NotBuiltException($"The command agniweb lacks its part {name}. Install it again.");
            await using FileStream file = new(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
            await packed.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }
    }
}
