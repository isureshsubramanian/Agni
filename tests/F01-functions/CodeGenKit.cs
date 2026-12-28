using Agni.Diagnostics;
using Agni.Emit;
using Agni.Tests.Foundation;
using Agni.TestRunner;

namespace Agni.Tests.Functions;

internal sealed class CodeGenKit : IDisposable
{
    public const string SampleLibraryOption = "--sample-library-program";

    private CodeGenKit(string folder)
    {
        Folder = folder;
    }

    public string Folder { get; }

    public string OutputFolder => Path.Combine(Folder, "out");

    public static CodeGenKit Open(string testName) => new(Repo.NewTempFolder("codegen-" + testName));

    public static string SamplePath(string name) => Path.Combine(Repo.Root, "tests", "F01-functions", "Samples", "codegen-" + name + ".agni");

    public async Task<CompileResult> CompileAsync(string source, string fileName, CancellationToken cancellationToken)
    {
        string root = ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");
        return await AgniCompiler
            .CompileAsync(source, fileName, OutputFolder, TargetProfiles.Default, root, WriterKit.RuntimeLibraryPath, cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ProgramFiles> CompileOrFailAsync(string source, string fileName, CancellationToken cancellationToken)
    {
        CompileResult result = await CompileAsync(source, fileName, cancellationToken).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            Check.Fail("the program should compile but did not:\n" + DiagnosticText.Format(result.Diagnostics) + string.Join("\n", result.Problems));
        }

        return result.Files!;
    }

    public async Task<ProcessResult> RunAsync(ProgramFiles files, CancellationToken cancellationToken, bool sampleLibrary = false)
    {
        string[] start = sampleLibrary ? [typeof(CodeGenKit).Assembly.Location, SampleLibraryOption, files.ProgramPath] : [files.ProgramPath];
        ProcessResult run = await ProcessRun
            .RunAsync(ProcessRun.DotnetPath(), start, Folder, environment: null, cancellationToken)
            .ConfigureAwait(false);
        return new ProcessResult(run.ExitCode, run.Output.ReplaceLineEndings("\n"), run.Error.ReplaceLineEndings("\n"));
    }

    public async Task<ProcessResult> CompileAndRunAsync(string source, string fileName, CancellationToken cancellationToken)
    {
        ProgramFiles files = await CompileOrFailAsync(source, fileName, cancellationToken).ConfigureAwait(false);
        return await RunAsync(files, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<ProcessResult> RunSourceAsync(string testName, string source, CancellationToken cancellationToken)
    {
        using CodeGenKit kit = Open(testName);
        return await kit.CompileAndRunAsync(source, testName + ".agni", cancellationToken).ConfigureAwait(false);
    }

    public static async Task PrintsAsync(string testName, string source, string expected, CancellationToken cancellationToken)
    {
        ProcessResult run = await RunSourceAsync(testName, source, cancellationToken).ConfigureAwait(false);
        Check.Equal(0, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(expected, run.Output, "what the program printed");
        Check.Equal(string.Empty, run.Error, "standard error");
    }

    public static async Task StopsAsync(string testName, string source, string expectedOutput, string expectedStop, CancellationToken cancellationToken)
    {
        ProcessResult run = await RunSourceAsync(testName, source, cancellationToken).ConfigureAwait(false);
        Check.Equal(70, run.ExitCode, "exit code. " + run.Error);
        Check.Equal(expectedOutput, run.Output, "what the program printed before it stopped");
        Check.Equal(expectedStop + "\n", run.Error, "the stop message on standard error");
    }

    public void Dispose()
    {
        if (Directory.Exists(Folder))
        {
            Directory.Delete(Folder, recursive: true);
        }
    }
}
