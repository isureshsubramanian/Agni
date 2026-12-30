using Agni.Lock;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Fallbacks;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class SingleFileCommands
{
    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public const string ExtraWordsRefused = "Agni programs cannot read extra words yet.";

    public const string CheckOption = "--check";

    public static StringComparison ExtensionComparison => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsBuilt(string name) => name is "database" or "check" or "build" or "run" or "fmt" or "test" or "contracts" or "spec" or "audit" or "verify" or "edit" or "explain" or "doc" or "assist";

    public static string? Detail(string name) => name switch
    {
        "database" => "Checks the commands in an Agni program using DATABASE_URL and writes agni.database.json when they fit.",
        "check" => "Checks one file for errors and writes nothing. When the file has promises, it also says how many were proved; agni verify gives the reasons.",
        "build" => "Builds a Native AOT executable for this system in bin/name, or bin/name.exe on Windows. The people who run it need no .NET. Keep any companion files named by the build beside the executable. Nothing is written when the file has errors." + StrictBuild.Detail + LibraryBuild.Detail,
        "run" => "Compiles into a private temporary folder, runs the program and deletes the folder. Give one .agni file. Agni programs cannot read extra words yet. The exit code is the program's own: 0, the number main gives back, or 70 when Agni stopped the program. Ctrl+C gives 130. "
            + "When a broken promise stops the program and name.baseline.json exists, that promise is flagged for re-review in it until a person clears it with --clear <function>.",
        "fmt" => "Rewrites the file in the one standard layout. A file with syntax errors is left as it is. With --check nothing is changed: it gives 0 when the file is already in the standard layout and 1 when it is not.",
        "test" => TestCommand.Detail,
        "contracts" => ContractsCommand.Detail + ExampleCommand.Detail + PackageContractsCommand.Detail,
        "spec" => SpecCommand.Detail,
        "audit" => AuditCommand.Detail,
        "verify" => VerifyCommand.Detail,
        "edit" => EditCommand.Detail,
        "explain" => ExplainCommand.Detail,
        "doc" => DocCommand.Detail,
        "assist" => AssistCommand.Detail,
        NewCommand.Name => NewCommand.Detail,
        _ => null,
    };

    public static IReadOnlyList<string> CheckOperands(string command, IReadOnlyList<string> operands, bool requireFile = true)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(operands);
        var problems = new List<string>();
        if (operands.Count == 0)
        {
            problems.Add($"'agni {command}' needs an .agni file, as in 'agni {command} hello.agni'.");
            return problems;
        }

        string path = operands[0];
        if (command == "test" && operands.Count > 2)
        {
            string extra = string.Join(' ', operands.Skip(1).Select(word => $"'{word}'"));
            problems.Add($"'agni test' takes one .agni file and at most one name filter, but {extra} came after '{ShownPaths.Slashes(path)}'.");
        }
        else if (command != "test" && operands.Count > 1)
        {
            string extra = string.Join(' ', operands.Skip(1).Select(word => $"'{word}'"));
            string reason = command == "run" ? " " + ExtraWordsRefused : string.Empty;
            problems.Add($"'agni {command}' takes one .agni file and nothing after it, but {extra} came after '{ShownPaths.Slashes(path)}'.{reason}");
        }

        if (Directory.Exists(path))
        {
            problems.Add($"'{ShownPaths.Slashes(path)}' is a folder, not a file. 'agni {command}' takes one .agni file.");
        }
        else if (!path.EndsWith(".agni", ExtensionComparison))
        {
            problems.Add($"'{ShownPaths.Slashes(path)}' is not an Agni file: Agni files end in .agni.");
        }
        else if (requireFile && !File.Exists(path))
        {
            problems.Add($"The file '{ShownPaths.Slashes(path)}' was not found.");
        }

        return problems;
    }

    public static async Task<int?> TryRunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        CommandInfo command = input.Command!;
        ExplainSubject? subject = null;
        IReadOnlyList<string> fileOperands = input.Operands;
        if (command.Name == "explain")
        {
            (subject, string? problem) = await ExplainCommand.ParseSubjectAsync(input.Operands, cancellationToken).ConfigureAwait(false);
            if (problem is not null)
            {
                return await AgniCommandLine.ReportUsageAsync([problem], input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            fileOperands = [subject!.Path];
        }

        if (command.Name == "assist")
        {
            return await AssistCommand.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command.Name == "database")
        {
            if (fileOperands.Count != 2 || fileOperands[0] != "check")
            {
                return await AgniCommandLine.ReportUsageAsync(["Write agni database check followed by one .agni file."],
                    input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            fileOperands = [fileOperands[1]];
        }

        if (!IsBuilt(command.Name))
        {
            return null;
        }

        if (fileOperands.Count == 0)
        {
            return await AgniCommandLine.ReportUsageAsync(CheckOperands(command.Name, fileOperands), input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command.Name == "contracts" && PackageContractsCommand.Handles(fileOperands[0]))
        {
            return await PackageContractsCommand.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (command.Name == "edit")
        {
            ProjectFound? editProject = null;
            if (File.Exists(fileOperands[0]))
            {
                (editProject, IReadOnlyList<string> editProblems) = await ProjectForAsync(fileOperands[0], cancellationToken).ConfigureAwait(false);
                if (editProblems.Count > 0)
                {
                    return await AgniCommandLine.ReportUsageAsync(editProblems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
                }

                if (editProject is not null)
                {
                    ProjectTarget.UseProject(editProject.File, editProject.FullPath, editProject.ShownPath, editProject.Text, editProject.LibrarySettings);
                }
            }

            try
            {
                return await EditCommand.RunAsync(input, output, error, cancellationToken).ConfigureAwait(false);
            }
            catch (PackageProblemsException refused)
            {
                return await ReportInputProblemsAsync(editProject?.FullPath ?? fileOperands[0], refused.Problems, false, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException && FileProblem.Find(exception) is null)
            {
                return await ReportInputProblemsAsync(fileOperands[0], [exception.Message], false, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        bool msbuild = command.Name == "build" && input.Options.ContainsKey("--msbuild");
        string? assemblyName = input.Options.GetValueOrDefault("--assembly-name");
        bool getTargetName = input.Options.ContainsKey("--get-target-name");
        bool logEntryFile = input.Options.ContainsKey("--log-entry-file");
        if ((msbuild && input.Json) || (assemblyName is not null && !msbuild)
            || (getTargetName && (!msbuild || assemblyName is null)))
        {
            return await AgniCommandLine.ReportUsageAsync(
                ["--msbuild and --json are mutually exclusive. --assembly-name requires --msbuild. --get-target-name requires --msbuild and --assembly-name."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (logEntryFile && (!msbuild || getTargetName))
        {
            return await AgniCommandLine.ReportUsageAsync(
                ["--log-entry-file requires --msbuild and cannot be combined with --get-target-name."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string> problems = CheckOperands(command.Name == "database" ? "database check" : command.Name, fileOperands, requireFile: !getTargetName && !msbuild);
        if (assemblyName is not null && (string.IsNullOrWhiteSpace(assemblyName)
            || assemblyName is "." or ".." || assemblyName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || assemblyName.Any(char.IsControl)))
        {
            problems = [.. problems, "The assembly name must be a valid file name."];
        }
        if (input.Options.TryGetValue(CommandCatalog.Report.Name, out string? reportOption) && reportOption is not null && Directory.Exists(reportOption))
        {
            problems = [.. problems, $"'{reportOption}' is a folder, not a file. '--report' takes a file path."];
        }

        if (command.Name == "contracts" && ContractsCommand.UsageProblem(input) is { } contractsProblem)
        {
            problems = [.. problems, contractsProblem];
        }
        else if (command.Name == "contracts" && input.Options.TryGetValue("--seen", out string? seen)
            && (SeenList.Parse(seen) is null || !input.Options.ContainsKey("--approve")
                || input.Options.GetValueOrDefault("--by") is not { } reviewer || !NamedApprovals.Valid(reviewer)
                || input.Options.ContainsKey("--clear") || ExampleCommand.Wanted(input)))
        {
            problems = [.. problems, $"{DiagnosticCodes.ApprovalFindingsUnseen.Code}: use --seen <finding id>[,<finding id>...] or --seen all with --approve --by <name>."];
        }

        if (command.Name == "doc" && DocCommand.UsageProblem(input) is { } docProblem)
        {
            problems = [.. problems, docProblem];
        }

        string path = fileOperands[0];
        if (problems.Count > 0)
        {
            return await ReportInputProblemsAsync(path, problems, msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string? destination = command.Name == "doc" && !input.Json
            ? input.Options.GetValueOrDefault(DocCommand.OutOption) ?? DocCommand.DefaultPath(path)
            : reportOption;
        if (destination is not null
            && await ProtectedOutput.ProblemAsync(path, destination, cancellationToken).ConfigureAwait(false) is { } outputProblem)
        {
            return await ReportInputProblemsAsync(path, [outputProblem], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        (ProjectFound? project, IReadOnlyList<Diagnostic> diagnostics, string? projectReadError) =
            await ReadProjectAsync(path, cancellationToken, describing: command.Name == "database").ConfigureAwait(false);
        if (msbuild && diagnostics.Count > 0)
        {
            await WriteBuildDiagnosticsAsync(error, path, diagnostics, [], cancellationToken).ConfigureAwait(false);
            return ExitCodes.Usage;
        }

        IReadOnlyList<string> projectProblems = ProjectProblems(diagnostics, projectReadError);
        if (projectProblems.Count > 0)
        {
            return await ReportInputProblemsAsync(path, projectProblems, msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (project is not null)
        {
            ProjectTarget.UseProject(project.File, project.FullPath, project.ShownPath, project.Text, project.LibrarySettings);
        }

        if (command.Name == "build" && LibraryBuild.UsageProblem(input, project is null ? null : ProjectTarget.Project) is { } libraryProblem)
        {
            return await ReportInputProblemsAsync(project?.FullPath ?? path, [libraryProblem], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        bool library = project is not null && LibraryBuild.IsLibrary(ProjectTarget.Project);
        if (getTargetName)
        {
            string targetName = library ? project!.File.Name! : assemblyName!;
            if (HandleLibrary.IsBundled(targetName) || targetName.Equals(HandleLibrary.DatabasePackage, StringComparison.OrdinalIgnoreCase))
            {
                return await ReportInputProblemsAsync(path, [$"{targetName} is reserved for the bundled library. Choose a different assembly name."],
                    msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            await output.WriteLineAsync(targetName.AsMemory(), cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        if (msbuild && library && !File.Exists(path))
        {
            (string? entry, string? entryProblem) = await LibraryEntry.FindInFolderAsync(
                Path.GetDirectoryName(Path.GetFullPath(path)) ?? ".", cancellationToken).ConfigureAwait(false);
            if (entry is null)
            {
                return await ReportInputProblemsAsync(project!.FullPath, [entryProblem!], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }

            path = Path.Combine(Path.GetDirectoryName(path) ?? string.Empty, Path.GetFileName(entry));
        }
        else if (msbuild && CheckOperands(command.Name, fileOperands) is { Count: > 0 } missing)
        {
            return await ReportInputProblemsAsync(path, missing, msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            if (logEntryFile)
            {
                await output.WriteLineAsync($"Agni build \"{path}\"".AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return await RunFileCommandAsync(command, input, path, subject, library, msbuild, output, error, cancellationToken).ConfigureAwait(false);
        }
        catch (PackageProblemsException refused)
        {
            return await ReportInputProblemsAsync(project?.FullPath ?? path, refused.Problems, msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<int> RunFileCommandAsync(
        CommandInfo command, CommandLineInput input, string path, ExplainSubject? subject, bool library, bool msbuild, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return await ReportInputProblemsAsync(path, [$"The file '{ShownPaths.Slashes(path)}' could not be read: {exception.Message}"], msbuild, input.Json, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        SourceInput source;
        try
        {
            source = new SourceInput(path, bytes);
        }
        catch (DecoderFallbackException)
        {
            return await ReportInputProblemsAsync(path, ["The input file is not valid UTF-8."], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }
        if (command.Name == "database")
        {
            return await ProjectCheckCommand.RunAsync(command.Name, source, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        CheckedProgram? program = null;
        if (command.Name is "check" or "build" or "run" or "test" or "verify" or "contracts" or "audit" or "spec" or "doc")
        {
            try
            {
                bool preview = command.Name == "contracts" && input.Options.ContainsKey("--diff");
                program = await ProgramCommands.LoadAsync(source.Path, source.Text, preview, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return await ReportInputProblemsAsync(path, [exception.Message], msbuild, input.Json, output, error, cancellationToken).ConfigureAwait(false);
            }
        }

        if (msbuild && program is { HasErrors: false }
            && library == program.Files.Values.Any(file => file.Main is not null && !ProofCode.IsProofFile(file.Tree.File.Path)))
        {
            await WriteBuildDiagnosticsAsync(error, path, [],
                [library ? "An Agni library cannot have a main function." : "The Agni program has no main function."],
                cancellationToken).ConfigureAwait(false);
            return ExitCodes.Failures;
        }

        if (command.Name == "build" && library && program is not null)
        {
            return await LibraryBuild.RunAsync(source, program, input, output, error, cancellationToken).ConfigureAwait(false);
        }

        bool usesModules = program is not null && AgniCompiler.UsesModules(program.EntryFile.Tree);
        bool wholeProgram = usesModules || (program is not null && (ProjectTarget.Project?.Project.Library is not null || PackageUses.Collect(program).Count > 0));
        if (program is { HasErrors: false } && (command.Name == "run" || (command.Name == "build" && !msbuild))
            && program.Files.Values.All(file => file.Main is null || ProofCode.IsProofFile(file.Tree.File.Path)))
        {
            return await RefuseLibraryAsync(command.Name, source.Path, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        return command.Name switch
        {
            "check" => await CheckAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "build" => await BuildAsync(source, program!, wholeProgram ? program : null, input, output, error, cancellationToken).ConfigureAwait(false),
            "run" => await RunAsync(source, program!, wholeProgram ? program : null, input.Json, output, error, cancellationToken).ConfigureAwait(false),
            "spec" => await SpecCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "audit" => await AuditCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "test" => await TestCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "contracts" when ExampleCommand.Wanted(input) => await ExampleCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "contracts" => await ContractsCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "verify" => await VerifyCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "doc" => await DocCommand.RunAsync(source, program!, input, output, error, cancellationToken).ConfigureAwait(false),
            "explain" => await ExplainCommand.RunAsync(source, subject!, input.Json, output, error, cancellationToken).ConfigureAwait(false),
            _ when input.Options.ContainsKey(CheckOption) => await FormatCheckAsync(source, input.Json, output, error, cancellationToken).ConfigureAwait(false),
            _ => await FormatAsync(source, input.Json, output, error, cancellationToken).ConfigureAwait(false),
        };
    }

    private static async Task<int> RefuseLibraryAsync(
        string command, string path, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        string message = command == "build"
            ? $"{ShownPaths.Slashes(path)} has no main, so there is no program to build. Use agni check or agni test for a library."
            : $"{ShownPaths.Slashes(path)} has no main, so there is nothing to run.";
        if (json)
        {
            await WriteJsonAsync(output, command, path, command == "run" ? "not-built" : "errors", ExitCodes.Failures, [], [message], _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await error.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> CheckAsync(SourceInput source, CheckedProgram checkedProgram, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        bool json = input.Json;
        string? reportPath = input.Options.GetValueOrDefault(CommandCatalog.Report.Name);
        Diagnostic[] diagnostics = [.. checkedProgram.AllDiagnostics];
        CoreProgram? program = checkedProgram.HasErrors ? null
            : await DeepWork.RunAsync(() => LibraryProvided.ForProjectVerification(CoreLowering.LowerProgram(checkedProgram, cancellationToken), ProjectTarget.Project), cancellationToken).ConfigureAwait(false);
        IReadOnlyList<string> problems = program is null
            ? []
            : await DeepWork.RunAsync(() => CodeGenerator.CheckProgram(program, allowLibrary: true), cancellationToken).ConfigureAwait(false);
        if (!HasErrors(diagnostics, problems))
        {
            diagnostics = [.. diagnostics, .. await ProgramCommands.LockAsync(checkedProgram, program, null, cancellationToken, includeWarnings: true).ConfigureAwait(false),
                .. await RequiredApprovals.MissingAsync(checkedProgram, Severity.Warning, cancellationToken).ConfigureAwait(false)];
        }

        if (reportPath is not null)
        {
            List<SarifEntry> entries = [.. diagnostics.Select(SarifEntry.FromDiagnostic)];
            foreach (string problem in problems)
            {
                entries.Add(new SarifEntry(DiagnosticCodes.MainShape.Code, Severity.Error, problem, source.Path, 1, 1));
            }

            await WriteReportAsync(reportPath, entries, cancellationToken).ConfigureAwait(false);
        }

        bool failed = HasErrors(diagnostics, problems);
        int code = failed ? ExitCodes.Failures : ExitCodes.Success;
        (string Counts, bool Broken)? proofs = null;
        if (!failed)
        {
            Agni.Cache.FolderCertificateStore? store = ProofCache.Open(input, source.Path);
            try
            {
                proofs = await ProofCountsAsync(program!, store, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                ProofCache.Close(store);
            }
        }
        if (json)
        {
            await WriteJsonAsync(output, "check", source.Path, failed ? "errors" : "checked", code, diagnostics, problems, w =>
            {
                if (proofs is not null)
                {
                    w.WriteString("proofs", proofs.Value.Counts);
                }
            }, cancellationToken).ConfigureAwait(false);
            return code;
        }

        await WriteDiagnosticsAsync(error, diagnostics, problems, cancellationToken).ConfigureAwait(false);
        await (failed ? error : output).WriteLineAsync(Summary(source.Path, diagnostics, problems).AsMemory(), cancellationToken).ConfigureAwait(false);
        if (proofs is not null)
        {
            await output.WriteLineAsync(("Promises: " + proofs.Value.Counts + " agni verify gives the reasons.").AsMemory(), cancellationToken).ConfigureAwait(false);
            if (proofs.Value.Broken)
            {
                await output.WriteLineAsync($"{CommandHint.Run("verify", source.Path)} to see the inputs that break them.".AsMemory(), cancellationToken).ConfigureAwait(false);
            }
        }

        return code;
    }

    private static async Task<(string Counts, bool Broken)?> ProofCountsAsync(CoreProgram program, Agni.Cache.ICertificateStore? store, CancellationToken cancellationToken)
    {
        if (!program.Functions.Concat(program.Lemmas).Any(static f => f.Promises.Count > 0)
            && !program.Functions.Any(static f => f.Name.Contains("$invariant$", StringComparison.Ordinal))
            && !(program.InterfaceImplementations.Count > 0 && program.InterfaceContracts.Values.Any(static c => c.Count > 0)))
        {
            return null;
        }

        VerificationReport report = await Counterexamples.VerifyAsync(
            program, new VerifyOptions { CertificateStore = store }, runMain: false, new ReplayRuns(), null, null, cancellationToken).ConfigureAwait(false);
        report = WrittenVerdicts.ForReport(program, report);
        string counts = VerifyCommand.Counts(report);
        const string NoPromises = "0 of 0 promises proved; ";
        if (report.Promises.Count == 0 && counts.StartsWith(NoPromises, StringComparison.Ordinal))
        {
            counts = counts[NoPromises.Length..];
        }

        return (counts, VerifyCommand.AnyBroken(report));
    }

    private static async Task<int> BuildAsync(SourceInput source, CheckedProgram checkedProgram, CheckedProgram? modules, CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        bool json = input.Json;
        string folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(source.Path)) ?? ".", "bin");
        bool msbuild = input.Options.ContainsKey("--msbuild");
        if (await RefuseLockedAsync("build", source, modules, json, output, error, msbuild, cancellationToken).ConfigureAwait(false) is int locked)
        {
            return locked;
        }

        Agni.Cache.FolderCertificateStore? store = ProofCache.Open(input, source.Path);
        CompileResult result;
        try
        {
            if (await StrictBuild.RefuseAsync("build", source, checkedProgram, json, msbuild, store, output, error, cancellationToken).ConfigureAwait(false) is int strict)
            {
                return strict;
            }

            void Waiting() => error.WriteLine($"Waiting for another agni build that is writing {FileProblem.Shown(folder)} to finish.");
            if (!msbuild)
            {
                NativeOutcome made = await NativeBuild.RunAsync(ShownPaths.Slashes(source.Path), folder, ProjectTarget.Project,
                    (input, record) => CompileAsync(source, modules, input, allowLibrary: false, store, null, cancellationToken,
                        lockPath: Path.Combine(Path.GetDirectoryName(input)!, ".lock"), nativeRecord: record),
                    error, Waiting, cancellationToken).ConfigureAwait(false);
                return await ReportNativeAsync(source, made, folder, json, output, error, cancellationToken).ConfigureAwait(false);
            }

            result = await CompileAsync(source, modules, folder, allowLibrary: true, store, input.Options.GetValueOrDefault("--assembly-name"), cancellationToken,
                waiting: Waiting).ConfigureAwait(false);
        }
        finally
        {
            ProofCache.Close(store);
        }

        if (result.Succeeded)
        {
            string entryName = ShownPaths.Slashes(Path.GetFileName(source.Path));
            string built = ShownPaths.Relative(result.Files!.ProgramPath);
            await output.WriteLineAsync($"Built {entryName} into {built}.".AsMemory(), cancellationToken).ConfigureAwait(false);
            await PackageRestore.WriteSecurityWarningsAsync(ProjectTarget.Project?.SecurityWarnings ?? [], error, cancellationToken).ConfigureAwait(false);
        }

        return await ReportBuildResultAsync(source.Path, result, error, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<int> ReportNativeAsync(SourceInput source, NativeOutcome made, string folder, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        IReadOnlyList<string> problems = [.. made.Compiled.Problems, .. made.Problems];
        if (made.Files is not { } files)
        {
            return await ReportRefusedAsync("build", source.Path, made.Compiled.Diagnostics, problems, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (json)
        {
            await WriteJsonAsync(output, "build", source.Path, "built", ExitCodes.Success, made.Compiled.Diagnostics, problems, w =>
            {
                w.WriteString("outputFolder", folder);
                w.WriteStartObject("files");
                w.WriteString("program", files.Program);
                w.WriteStartArray("beside");
                foreach (string file in files.Beside)
                {
                    w.WriteStringValue(file);
                }

                w.WriteEndArray();
                w.WriteEndObject();
                w.WriteString("replaced", files.Replaced);
                w.WriteStartArray("notes");
                foreach (string note in made.Notes)
                {
                    w.WriteStringValue(note);
                }

                w.WriteEndArray();
                PackageRestore.WriteSecurityWarnings(ProjectTarget.Project?.SecurityWarnings ?? [], w);
            }, cancellationToken).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        await WriteDiagnosticsAsync(error, made.Compiled.Diagnostics, problems, cancellationToken).ConfigureAwait(false);
        foreach (string note in made.Notes)
        {
            await error.WriteLineAsync(("Note from the tools: " + note).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        await PackageRestore.WriteSecurityWarningsAsync(ProjectTarget.Project?.SecurityWarnings ?? [], error, cancellationToken).ConfigureAwait(false);
        if (files.Replaced is { } replaced)
        {
            await error.WriteLineAsync($"{ShownPaths.Relative(replaced)} is gone: agni build now makes a program that starts by itself. If a debugger or a script needs the .dll, run {CommandHint.Bare("build", source.Path, " --msbuild")} there.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        string beside = files.Beside.Count == 0 ? string.Empty
            : $" The program needs {string.Join(" and ", files.Beside.Select(static file => Path.GetFileName(file)))} beside it, so keep them in the same folder.";
        await output.WriteLineAsync($"Built {ShownPaths.Slashes(source.Path)} into {ShownPaths.Relative(files.Program)}.{beside}".AsMemory(), cancellationToken).ConfigureAwait(false);
        if (OperatingSystem.IsLinux() && ProjectTarget.Project?.Libraries.NeedsCultures == true)
        {
            await output.WriteLineAsync("The SQL Server driver needs the ICU library on every machine that runs the program. Its package is named libicu, or libicu with a number.".AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> RunAsync(
        SourceInput source,
        CheckedProgram checkedProgram,
        CheckedProgram? modules,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (await RefuseLockedAsync("run", source, modules, json, output, error, false, cancellationToken).ConfigureAwait(false) is int locked)
        {
            return locked;
        }

        if (await StrictBuild.RefuseAsync("run", source, checkedProgram, json, false, null, output, error, cancellationToken).ConfigureAwait(false) is int strict)
        {
            return strict;
        }

        IReadOnlyList<Diagnostic> missing = await RequiredApprovals.MissingAsync(modules ?? checkedProgram, Severity.Warning, cancellationToken).ConfigureAwait(false);
        if (!json)
        {
            await WriteDiagnosticsAsync(error, [.. missing], [], cancellationToken).ConfigureAwait(false);
        }

        string folder = FilePaths.PrivateFolder("agni-run-");
        try
        {
            CompileResult result = await CompileAsync(source, modules, folder, allowLibrary: false, null, null, cancellationToken,
                lockPath: Path.Combine(folder, ".agni-run.lock")).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                return await ReportRefusedAsync("run", source.Path, result, json, output, error, cancellationToken).ConfigureAwait(false);
            }

            string dotnet = DotnetHost.Executable(DotnetHost.Root());
            if (!json)
            {
                await WriteDiagnosticsAsync(error, result.Diagnostics, result.Problems, cancellationToken).ConfigureAwait(false);
                using var tail = new FailureFeedback.TailWriter(error);
                int ran = await ProgramRunner.RunAsync(dotnet, result.Files!.ProgramPath, [], output, tail, cancellationToken).ConfigureAwait(false);
                await FailureFeedback.AfterRunAsync(source.Path, modules, ran, tail.Tail, json: false, error, cancellationToken).ConfigureAwait(false);
                return ran;
            }

            using var programOutput = new StringWriter(CultureInfo.InvariantCulture);
            using var programError = new StringWriter(CultureInfo.InvariantCulture);
            int code = await ProgramRunner.RunAsync(dotnet, result.Files!.ProgramPath, [], programOutput, programError, cancellationToken)
                .ConfigureAwait(false);
            (Agni.Lock.ReReviewFlag? flag, Diagnostic? flagError) = await FailureFeedback.AfterRunAsync(source.Path, modules, code, programError.ToString(), json: true, error, cancellationToken)
                .ConfigureAwait(false);
            IReadOnlyList<Diagnostic> runDiagnostics = flagError is null ? [.. result.Diagnostics, .. missing] : [.. result.Diagnostics, .. missing, flagError];
            await WriteJsonAsync(output, "run", source.Path, "ran", code, runDiagnostics, result.Problems, w =>
            {
                JsonText.WriteLong(w, "output", programOutput.ToString());
                JsonText.WriteLong(w, "error", programError.ToString());
                FailureFeedback.WriteFlag(w, flag);
            }, cancellationToken).ConfigureAwait(false);
            return code;
        }
        finally
        {
            TryDelete(folder);
        }
    }

    internal static async Task<int?> RefuseLockedAsync(
        string command, SourceInput source, CheckedProgram? modules, bool json, TextWriter output, TextWriter error, bool msbuild, CancellationToken cancellationToken)
    {
        CheckedProgram program = modules ?? await ProgramCommands.LoadAsync(source.Path, source.Text, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic> refused = await ProgramCommands.LockAsync(program, null, null, cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Diagnostic> notApproved = await ProgramCommands.LibraryApprovalsAsync(program, cancellationToken).ConfigureAwait(false);
        refused = [.. refused, .. notApproved.Where(d => !refused.Any(r => r.Code == d.Code && r.Message == d.Message))];
        if (command == "build")
        {
            refused = [.. refused, .. await RequiredApprovals.MissingAsync(program, Severity.Error, cancellationToken).ConfigureAwait(false)];
        }

        if (refused.Count == 0)
        {
            return null;
        }

        if (msbuild)
        {
            await WriteBuildDiagnosticsAsync(error, source.Path, refused, [], cancellationToken).ConfigureAwait(false);
        }
        else if (json)
        {
            await WriteJsonAsync(output, command, source.Path, command == "run" ? "not-built" : "errors", ExitCodes.Failures, refused, [], _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await WriteDiagnosticsAsync(error, refused, [], cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(Summary(source.Path, refused, []).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    private static async Task<int> FormatAsync(SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        FormatResult result = await DeepWork.RunAsync(() => Formatter.FormatText(source.Text, source.Path), cancellationToken).ConfigureAwait(false);
        if (!result.IsFormatted)
        {
            if (json)
            {
                await WriteFormatJsonAsync(output, source.Path, "not-formatted", false, ExitCodes.Failures, result.Reason, result.Diagnostics, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await error.WriteLineAsync($"{ShownPaths.Slashes(source.Path)} was not formatted. {result.Reason}".AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        bool changed = source.HasByteOrderMark || !string.Equals(result.Text, source.Text, StringComparison.Ordinal);
        if (changed)
        {
            try
            {
                await SavedTestBodies.ReplaceAsync(source.Path, source.Bytes, Utf8NoMark.GetBytes(result.Text), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw FileWriteException.From(source.Path, exception);
            }
        }

        if (json)
        {
            await WriteFormatJsonAsync(output, source.Path, changed ? "formatted" : "unchanged", changed, ExitCodes.Success, null, [], cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            string message = changed ? $"Formatted {ShownPaths.Slashes(source.Path)}." : $"{ShownPaths.Slashes(source.Path)} is already in the standard layout.";
            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<int> FormatCheckAsync(SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        FormatResult result = await DeepWork.RunAsync(() => Formatter.FormatText(source.Text, source.Path), cancellationToken).ConfigureAwait(false);
        bool inLayout = result.IsFormatted && !source.HasByteOrderMark && string.Equals(result.Text, source.Text, StringComparison.Ordinal);
        int code = inLayout ? ExitCodes.Success : ExitCodes.Failures;
        string status = !result.IsFormatted ? "not-formatted" : inLayout ? "unchanged" : "needs-formatting";
        LayoutDifference.Difference? difference = status == "needs-formatting"
            ? LayoutDifference.Find(source.Path, source.Text, result.Text, source.HasByteOrderMark)
            : null;
        if (json)
        {
            await WriteFormatJsonAsync(output, source.Path, status, false, code, result.IsFormatted ? null : result.Reason, result.Diagnostics, cancellationToken, difference).ConfigureAwait(false);
            return code;
        }

        string message = !result.IsFormatted
            ? $"{ShownPaths.Slashes(source.Path)} could not be checked. {result.Reason}"
            : inLayout
                ? $"{ShownPaths.Slashes(source.Path)} is already in the standard layout."
                : $"{ShownPaths.Slashes(source.Path)} is not in the standard layout. {CommandHint.Run("fmt", source.Path)} to rewrite it.";
        await (inLayout ? output : error).WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        if (difference is not null)
        {
            await error.WriteLineAsync(difference.Text.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return code;
    }

    internal sealed record ProjectFound(ProjectFile File, string FullPath, string ShownPath, string Text, LibrarySettings? LibrarySettings);

    internal static async Task<(ProjectFound? Project, IReadOnlyList<string> Problems)> ProjectForAsync(string sourcePath, CancellationToken cancellationToken)
    {
        (ProjectFound? project, IReadOnlyList<Diagnostic> diagnostics, string? problem) =
            await ReadProjectAsync(sourcePath, cancellationToken).ConfigureAwait(false);
        return (project, ProjectProblems(diagnostics, problem));
    }

    private static IReadOnlyList<string> ProjectProblems(IReadOnlyList<Diagnostic> diagnostics, string? problem) =>
        problem is null ? [.. diagnostics.Select(ProjectProblem)] : [problem];

    private static async Task<(ProjectFound? Project, IReadOnlyList<Diagnostic> Diagnostics, string? Problem)> ReadProjectAsync(
        string sourcePath, CancellationToken cancellationToken, bool describing = false)
    {
        string? found = ProjectFileReader.Find(sourcePath);
        if (found is null)
        {
            return (null, [], null);
        }

        string shown = ProjectFileReader.ShownPath(sourcePath, found);
        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(found, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, [], $"The project file '{shown}' could not be read: {exception.Message}");
        }

        ProjectFileReading reading = ProjectFileReader.Read(shown, bytes);
        if (reading.Project is null)
        {
            return (null, reading.Diagnostics, null);
        }

        LibrarySettings? settings;
        try
        {
            settings = describing
                ? reading.Project.Library is { } used ? new LibrarySettings(used.Package, used.Values, null) { IsDescribing = true } : null
                : ProjectLibraryFiles.Load(reading.Project with { Path = found });
        }
        catch (IOException exception)
        {
            return (null, [], exception.Message);
        }

        return (new ProjectFound(reading.Project, found, shown, Utf8NoMark.GetString(bytes).TrimStart('\uFEFF'), settings), [], null);
    }

    internal static string ProjectProblem(Diagnostic diagnostic)
    {
        ArgumentNullException.ThrowIfNull(diagnostic);
        LinePosition start = diagnostic.Location.Start;
        string where = diagnostic.HasPosition
            ? string.Create(CultureInfo.InvariantCulture, $":{start.Line}:{start.Column}")
            : string.Empty;
        return $"{diagnostic.Code}: {ShownPaths.Slashes(diagnostic.Location.File.Path)}{where}: {diagnostic.Message}";
    }

    internal static string CompileRoot()
    {
        string root = DotnetHost.Root() ?? string.Empty;
        return root.Length == 0 ? Path.GetPathRoot(Environment.CurrentDirectory) ?? "." : root;
    }

    private static Task<CompileResult> CompileAsync(SourceInput source, CheckedProgram? modules, string folder,
        bool allowLibrary, Agni.Cache.ICertificateStore? store, string? assemblyName, CancellationToken cancellationToken,
        string? lockPath = null, Action? waiting = null, string? nativeRecord = null)
    {
        var options = new CompileOptions
        {
            NamespaceName = ProjectTarget.Namespace,
            Libraries = ProjectTarget.Project?.Libraries,
            CertificateStore = store,
            AssemblyName = assemblyName,
            WritePublishManifest = assemblyName is not null,
            LockPath = lockPath,
            Waiting = waiting,
            NativeRecord = nativeRecord,
        };
        return modules is null
            ? AgniCompiler.CompileAsync(source.Text, source.Path, folder, ProjectTarget.Current, options, CompileRoot(), cancellationToken)
            : AgniCompiler.CompileAsync(modules, folder, ProjectTarget.Current, options, CompileRoot(), allowLibrary, cancellationToken);
    }

    internal static Task<int> ReportRefusedAsync(
        string command, string path, CompileResult result, bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken) =>
        ReportRefusedAsync(command, path, result.Diagnostics, result.Problems, json, output, error, cancellationToken);

    private static async Task<int> ReportRefusedAsync(
        string command,
        string path,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> problems,
        bool json,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (json)
        {
            string status = command == "run" ? "not-built" : "errors";
            await WriteJsonAsync(output, command, path, status, ExitCodes.Failures, diagnostics, problems, _ => { }, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            await WriteDiagnosticsAsync(error, diagnostics, problems, cancellationToken).ConfigureAwait(false);
            await error.WriteLineAsync(Summary(path, diagnostics, problems).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Failures;
    }

    internal static async Task<int> ReportBuildResultAsync(string path, CompileResult result, TextWriter error, CancellationToken cancellationToken)
    {
        await WriteBuildDiagnosticsAsync(error, path, result.Diagnostics, result.Problems, cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? ExitCodes.Success : ExitCodes.Failures;
    }

    internal static async Task<int> ReportInputProblemsAsync(string path, IReadOnlyList<string> problems, bool msbuild,
        bool json, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        if (!msbuild)
        {
            return await AgniCommandLine.ReportUsageAsync(problems, json, output, error, cancellationToken).ConfigureAwait(false);
        }

        await WriteBuildDiagnosticsAsync(error, path, [], problems, cancellationToken).ConfigureAwait(false);
        return ExitCodes.Usage;
    }

    internal static async Task WriteBuildDiagnosticsAsync(TextWriter writer, string path, IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> problems, CancellationToken cancellationToken)
    {
        foreach (Diagnostic diagnostic in diagnostics)
        {
            LinePosition start = diagnostic.Location.Start;
            string where = diagnostic.HasPosition
                ? string.Create(CultureInfo.InvariantCulture, $"({start.Line},{start.Column})")
                : string.Empty;
            string line = $"{ShownPaths.Diagnostic(diagnostic.Location.File.Path)}{where}: {DiagnosticText.SeverityWord(diagnostic.Severity)} {diagnostic.Code}: {diagnostic.Message}";
            await writer.WriteLineAsync(line.ReplaceLineEndings(" ").AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        foreach (string problem in problems)
        {
            int separator = problem.IndexOf(": ", StringComparison.Ordinal);
            string code = separator == 8 && DiagnosticCodes.All.Any(info => info.Code == problem[..separator])
                ? problem[..separator]
                : DiagnosticCodes.BuildFailed.Code;
            string message = code == DiagnosticCodes.BuildFailed.Code ? problem : problem[(separator + 2)..];
            string line = $"{ShownPaths.Diagnostic(path)}(1,1): error {code}: {message}";
            await writer.WriteLineAsync(line.ReplaceLineEndings(" ").AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    internal static bool HasErrors(IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> problems) =>
        problems.Count > 0 || diagnostics.Any(d => d.Severity == Severity.Error);

    internal static string Summary(string path, IReadOnlyList<Diagnostic> diagnostics, IReadOnlyList<string> problems)
    {
        int errors = diagnostics.Count(d => d.Severity == Severity.Error) + problems.Count;
        int warnings = diagnostics.Count(d => d.Severity == Severity.Warning);
        string errorText = errors switch
        {
            0 => "no errors",
            1 => "1 error",
            _ => string.Create(CultureInfo.InvariantCulture, $"{errors} errors"),
        };
        string warningText = warnings switch
        {
            0 => string.Empty,
            1 => ", 1 warning",
            _ => string.Create(CultureInfo.InvariantCulture, $", {warnings} warnings"),
        };
        return $"{ShownPaths.Source(path)}: {errorText}{warningText}.";
    }

    internal static async Task WriteDiagnosticsAsync(
        TextWriter writer,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> problems,
        CancellationToken cancellationToken)
    {
        if (diagnostics.Count > 0)
        {
            await writer.WriteAsync(DiagnosticText.Format(diagnostics).AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        foreach (string problem in problems)
        {
            await writer.WriteLineAsync(("error: " + problem).AsMemory(), cancellationToken).ConfigureAwait(false);
        }
    }

    internal static async Task WriteJsonAsync(
        TextWriter output,
        string command,
        string path,
        string status,
        int exitCode,
        IReadOnlyList<Diagnostic> diagnostics,
        IReadOnlyList<string> problems,
        Action<Utf8JsonWriter> extra,
        CancellationToken cancellationToken)
    {
        string json = AgniCommandLine.Json(command, w =>
        {
            w.WriteBoolean("ok", exitCode == ExitCodes.Success);
            w.WriteString("status", status);
            w.WriteString("file", ShownPaths.Source(path));
            w.WriteNumber("exitCode", exitCode);
            extra(w);
            w.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
            w.WriteStartArray("diagnostics");
            foreach (Diagnostic diagnostic in diagnostics)
            {
                DiagnosticJson.WriteDiagnostic(w, diagnostic);
            }

            w.WriteEndArray();
            w.WriteStartArray("problems");
            foreach (string problem in problems)
            {
                w.WriteStringValue(problem);
            }

            w.WriteEndArray();
        });
        await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteFormatJsonAsync(
        TextWriter output,
        string path,
        string status,
        bool changed,
        int exitCode,
        string? reason,
        IReadOnlyList<Diagnostic> diagnostics,
        CancellationToken cancellationToken,
        LayoutDifference.Difference? difference = null)
    {
        string json = AgniCommandLine.Json("fmt", w =>
        {
            w.WriteBoolean("ok", exitCode == ExitCodes.Success);
            w.WriteString("status", status);
            w.WriteString("file", ShownPaths.Source(path));
            w.WriteBoolean("changed", changed);
            w.WriteNumber("exitCode", exitCode);
            w.WriteNumber("formatVersion", DiagnosticJson.FormatVersion);
            w.WriteStartArray("diagnostics");
            foreach (Diagnostic diagnostic in diagnostics)
            {
                DiagnosticJson.WriteDiagnostic(w, diagnostic);
            }

            w.WriteEndArray();
            if (difference is not null)
            {
                w.WriteStartObject("firstDifference");
                w.WriteString("file", ShownPaths.Source(difference.File));
                if (difference.Line is int line)
                {
                    w.WriteNumber("line", line);
                }
                else
                {
                    w.WriteNull("line");
                }

                w.WriteString("fileHas", difference.FileHas);
                w.WriteString("layoutWants", difference.LayoutWants);
                w.WriteEndObject();
            }

            if (reason is not null)
            {
                w.WriteString("reason", reason);
            }
        });
        await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
    }

    internal static async Task WriteReportAsync(string reportPath, IEnumerable<SarifEntry> entries, CancellationToken cancellationToken)
    {
        try
        {
            await SarifReport.WriteFileAsync(reportPath, entries, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw FileWriteException.From(reportPath, exception);
        }
    }

    internal static void TryDelete(string folder)
    {
        try
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }
    }

    internal sealed class SourceInput
    {
        public SourceInput(string path, byte[] bytes)
        {
            Path = path;
            Bytes = bytes;
            HasByteOrderMark = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            Text = Utf8NoMark.GetString(bytes, HasByteOrderMark ? 3 : 0, bytes.Length - (HasByteOrderMark ? 3 : 0));
        }

        public string Path { get; }

        public byte[] Bytes { get; }

        public string Text { get; }

        public bool HasByteOrderMark { get; }
    }
}
