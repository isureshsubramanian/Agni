using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;
using Agni.Tests.Foundation;

namespace Agni.Tests.AgentKit;

internal sealed record Example(string Name, string SourcePath)
{
    public string FileName => Name + ".agni";

    public string Folder => Path.GetDirectoryName(SourcePath)!;

    public string Expected(string extension)
    {
        string path = Path.Combine(Folder, Name + extension);
        return File.Exists(path) ? File.ReadAllText(path).ReplaceLineEndings("\n") : string.Empty;
    }

    public int ExpectedExitCode
    {
        get
        {
            string recorded = Expected(".exit").Trim();
            return recorded.Length == 0 ? 0 : int.Parse(recorded, CultureInfo.InvariantCulture);
        }
    }

    public bool HasTests => File.ReadAllLines(SourcePath).Any(line => line.StartsWith("test \"", StringComparison.Ordinal));
}

internal static class KitFiles
{
    public static string SkillFolder => Path.Combine(Repo.Root, "skills", "agni");

    public static string SkillPath => Path.Combine(SkillFolder, "SKILL.md");

    public static string LanguagePath => Path.Combine(SkillFolder, "LANGUAGE.md");

    public static string ProofsPath => Path.Combine(SkillFolder, "PROOFS.md");

    public static string ProofMessagesPath => Path.Combine(SkillFolder, "PROOF-MESSAGES.md");

    public static string ErrorsPath => Path.Combine(SkillFolder, "ERRORS.md");

    public static string WebErrorsPath => Path.Combine(SkillFolder, "WEB-ERRORS.md");

    public static string DatabasePath => Path.Combine(SkillFolder, "DATABASE.md");

    public static string JsonPath => Path.Combine(SkillFolder, "JSON.md");

    public static string WebPath => Path.Combine(SkillFolder, "WEB.md");

    public static string WebAccountsPath => Path.Combine(SkillFolder, "WEB-ACCOUNTS.md");

    public static IReadOnlyList<string> TextPaths => [SkillPath, LanguagePath, DatabasePath, JsonPath, WebPath, WebAccountsPath, ProofsPath, ProofMessagesPath, ErrorsPath, WebErrorsPath];

    public const int MostLinesPerTextFile = 800;

    public static async Task<string> ReadTextAsync(string path, CancellationToken cancellationToken) =>
        (await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");

    public static async Task<string> AllTextAsync(CancellationToken cancellationToken)
    {
        var parts = new List<string>();
        foreach (string path in TextPaths)
        {
            parts.Add(await ReadTextAsync(path, cancellationToken).ConfigureAwait(false));
        }

        return string.Join("\n", parts);
    }

    public static string GrammarPath => Path.Combine(SkillFolder, "grammar.ebnf");

    public static string SamplesFolder => Path.Combine(Repo.Root, "tests", "F05-agentkit", "Samples");

    public static string AgniProgram
    {
        get
        {
            string here = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string configuration = Path.GetFileName(here);
            string bin = Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;
            return Path.Combine(bin, "Agni.Cli", configuration, "agni.dll");
        }
    }

    public static IReadOnlyList<Example> Examples() =>
        [.. Directory.EnumerateFiles(Path.Combine(SkillFolder, "examples"), "*.agni")
            .Order(StringComparer.Ordinal)
            .Select(path => new Example(Path.GetFileNameWithoutExtension(path), path))];

    public static Example ExampleNamed(string name) =>
        Examples().FirstOrDefault(e => e.Name == name)
        ?? throw new CheckFailedException($"The example '{name}.agni' is missing from skills/agni/examples.");

    public static IReadOnlyList<string> Samples(string prefix) =>
        [.. Directory.EnumerateFiles(SamplesFolder, prefix + "-*.agni").Order(StringComparer.Ordinal)];

    public static GrammarReader Grammar() => new(EbnfGrammar.Parse(File.ReadAllText(GrammarPath)));

    public static IReadOnlyList<Diagnostic> ParserDiagnostics(string path) =>
        Parser.Parse(new SourceFile(Path.GetFileName(path), File.ReadAllText(path))).Diagnostics;

    public static IReadOnlyList<Diagnostic> CompilerErrors(string path)
    {
        SyntaxTree tree = Parser.Parse(new SourceFile(Path.GetFileName(path), File.ReadAllText(path)));
        return [.. Checker.Check(tree).AllDiagnostics.Where(d => d.Severity == Severity.Error)];
    }

    public static async Task<ProcessResult> AgniAsync(Example example, CancellationToken cancellationToken, params string[] arguments)
    {
        string folder = Repo.NewTempFolder("kit-" + example.Name);
        try
        {
            string copy = Path.Combine(folder, example.FileName);
            byte[] bytes = await File.ReadAllBytesAsync(example.SourcePath, cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(copy, bytes, cancellationToken).ConfigureAwait(false);
            ProcessResult run = await ProcessRun
                .RunAsync(ProcessRun.DotnetPath(), [AgniProgram, .. arguments, example.FileName], folder, environment: null, cancellationToken)
                .ConfigureAwait(false);
            return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
        }
        finally
        {
            TryDelete(folder);
        }
    }

    private static void TryDelete(string folder)
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
            return;
        }
        catch (UnauthorizedAccessException)
        {
            return;
        }
    }

    public static async Task RunMatchesRecordingAsync(string name, CancellationToken cancellationToken)
    {
        Example example = ExampleNamed(name);
        ProcessResult result = await AgniAsync(example, cancellationToken, "run").ConfigureAwait(false);
        Check.Equal(example.Expected(".out"), result.Output, $"{example.FileName}: printed output");
        Check.Equal(example.Expected(".err"), result.Error, $"{example.FileName}: error output");
        Check.Equal(example.ExpectedExitCode, result.ExitCode, $"{example.FileName}: exit code");
    }
}
