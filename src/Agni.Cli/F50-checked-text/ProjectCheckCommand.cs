using System.Reflection;
using System.Text.Json.Nodes;
using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Semantics;
using CheckedProgram = Agni.Semantics.CheckedProgram;
using SourceLocation = Agni.Diagnostics.SourceLocation;

namespace Agni.Cli;

internal static class ProjectCheckCommand
{
    private const string CultureSwitch = "System.Globalization.Invariant";

    private sealed record TextFound(SourceFile File, CheckedTextUse Use);

    private sealed record TextProblemFound(Diagnostic Diagnostic, string Written);

    public static async Task<int> RunAsync(string section, SingleFileCommands.SourceInput source, bool json, TextWriter output, TextWriter error, CancellationToken stop)
    {
        ProjectPackages? project = ProjectTarget.Project;
        ProjectLibrary? library = project?.Project.Library is { } named && ProjectLibrary.Find(named.Package) is { } found && found.Section == section ? found : null;
        if (library is not null && project!.Project.Library is { NeedsCultures: true } && WithoutCultures)
        {
            return await RunWithCulturesAsync(section, output, error, stop).ConfigureAwait(false);
        }

        SourceFile entry = new(source.Path, source.Text);
        List<Diagnostic> diagnostics = [];
        List<TextProblemFound> problems = [];
        ProjectAnswer? answer = null;
        if (library is null)
        {
            diagnostics.Add(At(DiagnosticCodes.DatabaseProjectRequired, null, entry));
        }
        else
        {
            CheckedProgram program = await ProgramCommands.LoadAsync(source.Path, source.Text, stop).ConfigureAwait(false);
            diagnostics.AddRange(program.AllDiagnostics);
            if (!program.HasErrors)
            {
                string path = ProjectLibraryFiles.PathFor(project!.FullPath, library);
                TextFound[] texts = [.. ProgramCommands.InFileOrder(program).SelectMany(static file => file.CheckedTexts.Select(use => new TextFound(file.Tree.File, use)))
                    .Where(text => text.Use.Package == library.Package)];
                try
                {
                    string? before = File.Exists(path) ? await File.ReadAllTextAsync(path, stop).ConfigureAwait(false) : null;
                    answer = await library.CheckAsync(QuestionFor(project.Project.Library!.Values, texts, before), stop).ConfigureAwait(false);
                    foreach (ProjectProblem problem in answer.Problems)
                    {
                        DiagnosticCodeInfo code = DiagnosticCodes.Find(problem.Code)!;
                        if (problem.Text is { } index)
                        {
                            (SourceFile file, CheckedTextUse use) = texts[index];
                            problems.Add(new TextProblemFound(
                                new Diagnostic(code.Code, Severity.Error, problem.Message ?? code.Explanation, new SourceLocation(file, use.Span)), use.Written));
                        }
                        else
                        {
                            diagnostics.Add(At(code, problem.Message, entry));
                        }
                    }

                    if (answer.Problems.Count == 0 && diagnostics.All(static d => d.Severity != Severity.Error))
                    {
                        await SaveAsync(path, answer.Saved!, stop).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    diagnostics.Add(At(DiagnosticCodes.DatabaseDescriptionNotWritten, null, entry));
                }
            }
        }

        bool failed = diagnostics.Any(static d => d.Severity == Severity.Error) || problems.Count > 0;
        int exit = failed ? ExitCodes.Failures : ExitCodes.Success;
        IReadOnlyList<string> setup = answer?.Setup ?? [];
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, section + " check", source.Path, failed ? "errors" : "checked", exit,
                [.. diagnostics, .. problems.Select(static problem => problem.Diagnostic)], [], writer =>
                {
                    writer.WriteStartArray("commandProblems");
                    foreach (TextProblemFound problem in problems)
                    {
                        writer.WriteStartObject();
                        writer.WriteString("file", ShownPaths.Source(problem.Diagnostic.Location.File.Path));
                        writer.WriteNumber("line", problem.Diagnostic.Location.Start.Line);
                        writer.WriteString("command", problem.Written);
                        writer.WriteString("reason", problem.Diagnostic.Message);
                        writer.WriteEndObject();
                    }

                    writer.WriteEndArray();
                    writer.WriteStartArray("setup");
                    foreach (string statement in setup)
                    {
                        writer.WriteStringValue(statement);
                    }

                    writer.WriteEndArray();
                    if (answer?.Advice is { } advice)
                    {
                        writer.WriteString("recommendation", advice);
                    }
                }, stop).ConfigureAwait(false);
            return exit;
        }

        await SingleFileCommands.WriteDiagnosticsAsync(error, diagnostics, [], stop).ConfigureAwait(false);
        foreach (TextProblemFound problem in problems)
        {
            await SingleFileCommands.WriteDiagnosticsAsync(error, [problem.Diagnostic], [], stop).ConfigureAwait(false);
            await error.WriteLineAsync(problem.Written.AsMemory(), stop).ConfigureAwait(false);
        }

        foreach (string statement in setup)
        {
            await error.WriteLineAsync(statement.AsMemory(), stop).ConfigureAwait(false);
        }

        if (!failed && answer is not null)
        {
            await output.WriteLineAsync(answer.Done.AsMemory(), stop).ConfigureAwait(false);
        }

        if (answer?.Advice is { } shown)
        {
            await output.WriteLineAsync(shown.AsMemory(), stop).ConfigureAwait(false);
        }

        return exit;
    }

    private static ProjectQuestion QuestionFor(IReadOnlyDictionary<string, string> settings, TextFound[] texts, string? before) =>
        new(settings, [.. texts.Select(text => new TextQuestion(text.Use.Written, text.Use.Function, text.Use.Values,
            text.Use.Fields?.Select(static field => new TextField(field.Name, field.Type)).ToArray(), settings))], before);

    private static async Task SaveAsync(string path, string text, CancellationToken stop)
    {
        if (File.Exists(path) && string.Equals(await File.ReadAllTextAsync(path, stop).ConfigureAwait(false), text, StringComparison.Ordinal))
        {
            return;
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            await File.WriteAllTextAsync(temporary, text, stop).ConfigureAwait(false);
            stop.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static bool WithoutCultures =>
        AppContext.TryGetSwitch(CultureSwitch, out bool invariant) && invariant
        && Assembly.GetEntryAssembly() == typeof(ProjectCheckCommand).Assembly;

    private static async Task<int> RunWithCulturesAsync(string section, TextWriter output, TextWriter error, CancellationToken stop)
    {
        string tool = typeof(ProjectCheckCommand).Assembly.Location;
        JsonNode settings = JsonNode.Parse(await File.ReadAllTextAsync(Path.ChangeExtension(tool, ".runtimeconfig.json"), stop).ConfigureAwait(false))!;
        settings["runtimeOptions"]!["configProperties"]![CultureSwitch] = false;
        DirectoryInfo folder = Directory.CreateTempSubdirectory($"agni-{section}-");
        try
        {
            string path = Path.Combine(folder.FullName, "agni.runtimeconfig.json");
            await File.WriteAllTextAsync(path, settings.ToJsonString(), stop).ConfigureAwait(false);
            return await ProgramRunner.RunAsync(DotnetHost.Executable(DotnetHost.Root()), "exec",
                ["--runtimeconfig", path, tool, .. Environment.GetCommandLineArgs().Skip(1)],
                new Dictionary<string, string>(), output, error, stop).ConfigureAwait(false);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    private static Diagnostic At(DiagnosticCodeInfo code, string? message, SourceFile file) =>
        new(code.Code, Severity.Error, message ?? code.Explanation, new SourceLocation(file, new TextSpan(0, 0)));
}
