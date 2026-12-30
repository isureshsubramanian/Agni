using System.Collections;
using System.Text.Json;
using Agni.Cli;

namespace AgniWeb.Tool;

internal sealed record BuiltProgram(string File, IReadOnlyList<string> Beside)
{
    internal IReadOnlyList<string> Warnings { get; init; } = [];
    internal IReadOnlyList<ReleaseFile> Files { get; init; } = [];
    internal IReadOnlyList<PackageReview> Reviews { get; init; } = [];
    internal IReadOnlyList<PackagePart> Packages { get; init; } = [];
}

internal sealed class AgniCommand(string file, string temporary)
{
    public const string Needed = "2.0.0";

    private const string Advice = $"Install it with: dotnet tool install --global agni --version {Needed}";

    private readonly Dictionary<string, string> environment = Surroundings(temporary);

    public static string Find(string searchPath)
    {
        string name = OperatingSystem.IsWindows() ? "agni.exe" : "agni";
        return searchPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(Path.IsPathFullyQualified)
            .Select(folder => Path.Combine(folder, name))
            .FirstOrDefault(File.Exists)
            ?? throw new NotBuiltException($"The command agni was not found. {Advice}");
    }

    public async Task CheckVersionAsync(CancellationToken cancellationToken)
    {
        (int exit, string output) = await RunAsync(["--version"], Path.GetTempPath(), cancellationToken).ConfigureAwait(false);
        string found = output.Trim();
        if (exit != 0 || found != Needed)
        {
            throw new NotBuiltException($"agniweb needs agni {Needed}, and this computer has {(exit == 0 && Version.TryParse(found, out _) ? found : "one that does not tell its version")}. {Advice}");
        }
    }

    public async Task CheckProgramAsync(string source, CancellationToken cancellationToken)
    {
        (int exit, string output) = await RunAsync(["check", Path.GetFileName(source)], FolderOf(source), cancellationToken).ConfigureAwait(false);
        if (exit != 0)
        {
            throw new NotBuiltException("Agni found mistakes in the program:\n" + output.TrimEnd());
        }
    }

    public async Task<BuiltProgram> BuildAsync(string source, IReadOnlyList<PackagePart> packages, CancellationToken cancellationToken)
    {
        (int exit, string output) = await RunAsync(["build", Path.GetFileName(source), "--json"], FolderOf(source), cancellationToken).ConfigureAwait(false);
        string? line = output.ReplaceLineEndings("\n").Split('\n').FirstOrDefault(static line => line.StartsWith('{'));
        if (line is not null)
        {
            try
            {
                using JsonDocument result = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false });
                if (exit == 0 && result.RootElement.TryGetProperty("files", out JsonElement files) && files.ValueKind == JsonValueKind.Object)
                {
                    return new BuiltProgram(Text(files.GetProperty("program")), [.. files.GetProperty("beside").EnumerateArray().Select(Text)])
                    {
                        Packages = packages,
                        Warnings = PackageWarnings.Read(result.RootElement, packages, cancellationToken),
                    };
                }

                output = result.RootElement.TryGetProperty("problems", out JsonElement problems) && problems.GetArrayLength() > 0
                    ? string.Join('\n', problems.EnumerateArray().Select(static problem => problem.ToString()))
                    : output;
            }
            catch (Exception problem) when (problem is JsonException or KeyNotFoundException or InvalidOperationException)
            {
                throw new NotBuiltException("The answer of agni build was not clear, so nothing was made.", problem);
            }
        }

        throw new NotBuiltException("agni build did not make the program:\n" + output.TrimEnd());
    }

    private static string Text(JsonElement value) => value.GetString() ?? throw new KeyNotFoundException();

    private static string FolderOf(string source) => Path.GetDirectoryName(source) ?? source;

    private static Dictionary<string, string> Surroundings(string temporary)
    {
        Dictionary<string, string> all = new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry entry in Environment.GetEnvironmentVariables())
        {
            all[(string)entry.Key] = entry.Value as string ?? "";
        }

        foreach (string name in OperatingSystem.IsWindows() ? ["TEMP", "TMP"] : new[] { "TMPDIR" })
        {
            all[name] = temporary;
        }

        foreach (string name in all.Keys.Where(static name =>
            name.Equals("ImportProjectExtensionProps", StringComparison.OrdinalIgnoreCase)
            || name.Equals("ImportProjectExtensionTargets", StringComparison.OrdinalIgnoreCase)).ToArray())
        {
            all.Remove(name);
        }

        all["ImportProjectExtensionProps"] = "false";
        all["ImportProjectExtensionTargets"] = "false";
        return all;
    }

    private Task<(int ExitCode, string Output)> RunAsync(string[] arguments, string folder, CancellationToken cancellationToken) =>
        NativeTools.RunAsync(file, arguments, folder, environment, cancellationToken);
}
