using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.SpecQuality;

namespace Agni.Cli;

internal static class DocCommand
{
    public const string OutOption = "--out";

    public static readonly OptionInfo Out = new(OutOption, "<path>", "write the Markdown reference to this file instead of doc/<name>.md");

    public const string Detail =
        "Writes a Markdown reference of the file and the files it uses as doc/<name>.md beside the file, where name is the file's name without .agni. "
        + "It lists every pub function with its first line, its intent line and each promise with its plain reading, the same one agni contracts shows, "
        + "and its verdict from agni verify; then the pub records, choices and interfaces, and the type rules and keeper rules in plain words. "
        + "--out <path> writes the reference there instead. With --json the reference is written as JSON on standard output and no file is written. "
        + "The same code always gives the same bytes. Nothing is written when the code has errors.";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public static string? UsageProblem(CommandLineInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        if (!input.Options.TryGetValue(OutOption, out string? target) || target is null)
        {
            return null;
        }

        if (input.Json)
        {
            return "--out cannot be combined with --json: with --json the reference goes to standard output and no file is written.";
        }

        if (string.IsNullOrWhiteSpace(target))
        {
            return "--out needs a file path, for example --out doc/shop.md.";
        }

        return Directory.Exists(target) ? $"'{target}' is a folder, not a file. '--out' takes a file path." : null;
    }

    public static string DefaultPath(string entryPath)
    {
        ArgumentNullException.ThrowIfNull(entryPath);
        string folder = Path.GetDirectoryName(entryPath) ?? string.Empty;
        return Path.Combine(folder, "doc", LibraryName(entryPath) + ".md");
    }

    public static string LibraryName(string entryPath) => Path.GetFileNameWithoutExtension(entryPath);

    public static async Task<int> RunAsync(
        SingleFileCommands.SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(checkedProgram);
        ArgumentNullException.ThrowIfNull(input);
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        if (checkedProgram.HasErrors)
        {
            if (input.Json)
            {
                await SingleFileCommands.WriteJsonAsync(output, "doc", source.Path, "errors", ExitCodes.Failures, diagnostics, [], _ => { }, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
                await error.WriteLineAsync(
                    (SingleFileCommands.Summary(source.Path, diagnostics, []) + " The reference is written once the code has no errors.").AsMemory(),
                    cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        CoreProgram program = await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.Lower(checkedProgram), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        VerificationReport report = await Counterexamples.VerifyAsync(program, runMain: false, cancellationToken).ConfigureAwait(false);
        var files = ProgramCommands.InFileOrder(checkedProgram)
            .Select(file => (file.Tree, ContractsCommand.Sheet(checkedProgram, file, program, report)))
            .ToArray();
        LibraryReference reference = LibraryReference.Build(LibraryName(source.Path), files, contract => LibraryProvided.WithImplementations(contract, program, report));
        if (input.Json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "doc", source.Path, "listed", ExitCodes.Success, diagnostics, [], reference.Write, cancellationToken)
                .ConfigureAwait(false);
            return ExitCodes.Success;
        }

        string target = input.Options.GetValueOrDefault(OutOption) ?? DefaultPath(source.Path);
        try
        {
            string? folder = Path.GetDirectoryName(Path.GetFullPath(target));
            if (folder is not null)
            {
                Directory.CreateDirectory(folder);
            }

            await File.WriteAllBytesAsync(target, Utf8NoMark.GetBytes(reference.Markdown()), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync($"The reference could not be written to '{target}': {exception.Message}".AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Failures;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], cancellationToken).ConfigureAwait(false);
        await output.WriteLineAsync($"Wrote the reference of {LibraryName(source.Path)} to {target}.".AsMemory(), cancellationToken).ConfigureAwait(false);
        return ExitCodes.Success;
    }
}
