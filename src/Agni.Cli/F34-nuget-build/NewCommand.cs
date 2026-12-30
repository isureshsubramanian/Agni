using System.Text;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal static class NewCommand
{
    public const string Name = "new";

    public const string StartingVersion = "0.1.0";

    public const string LibraryOption = "--lib";

    public static readonly OptionInfo Library = new(LibraryOption, null, "make a library project instead of a program");

    public const string Detail =
        "Creates a folder with this name holding agni.toml (the project file: name, version 0.1.0 and the default target), "
        + "main.agni (a program that prints a greeting), .gitignore, .vscode/tasks.json, .vscode/launch.json, "
        + ".vscode/settings.json, .vscode/extensions.json and .github/workflows/agni.yml. "
        + "A folder that already exists and is not empty is left as it is. "
        + "With --lib, as in 'agni new --lib shop', it makes a library instead: agni.toml also says kind = \"library\" and has authors and description lines, "
        + "<name>.agni replaces main.agni and holds one pub fn with one test, .vscode/launch.json is omitted and .vscode/tasks.json has no agni run task. "
        + "The library workflow also runs agni build --pack.";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public static string ProjectFileText(string name) =>
        $"name = \"{name}\"\nversion = \"{StartingVersion}\"\ntarget = \"{TargetProfiles.Default.Moniker}\"\n" + ApprovalsHint;

    public const string ApprovalsHint = "# Remove the # below to stop agni build while a file has promises that no person approved.\n# approvals = \"required\"\n";

    public static string MainText(string name) =>
        $"fn main() {{\n    print(\"Hello from {name}!\")\n}}\n";

    public static string LibraryProjectFileText(string name) =>
        ProjectFileText(name)
        + $"kind = \"{ProjectFileReader.LibraryKind}\"\nauthors = \"{name} authors\"\ndescription = \"The {name} library.\"\n";

    public static string LibraryText() =>
        "\n\u002F\u002F Gives a greeting for the person with this name.\npub fn greeting(person: Text) -> Text {\n    return \"Hello, {person}!\"\n}\n\n"
        + "test \"greeting names the person\" {\n    assert greeting(\"Asha\") == \"Hello, Asha!\"\n}\n";

    public const string IgnoreText = "bin/\nobj/\n.agni/\n";

    public static async Task<int> RunAsync(CommandLineInput input, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        List<string> problems = CheckOperands(input.Operands);
        bool library = input.Options.ContainsKey(LibraryOption);
        if (library && problems.Count == 0 && await LibraryNameProblemAsync(input.Operands[0], cancellationToken).ConfigureAwait(false) is { } nameProblem)
        {
            problems.Add(nameProblem);
        }

        if (problems.Count > 0)
        {
            return await AgniCommandLine.ReportUsageAsync(problems, input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        string name = input.Operands[0];
        string source = library ? name + ".agni" : "main.agni";
        string folder = Path.GetFullPath(name);
        if (File.Exists(folder))
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"'{name}' is already a file. 'agni new' creates a new folder; choose another name."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
        {
            return await AgniCommandLine.ReportUsageAsync(
                [$"The folder '{name}' already exists and is not empty. 'agni new' changes nothing in it; choose another name or empty the folder."],
                input.Json, output, error, cancellationToken).ConfigureAwait(false);
        }

        List<(string File, string Text)> files =
        [
            (ProjectFileReader.FileName, library ? LibraryProjectFileText(name) : ProjectFileText(name)),
            (source, library ? LibraryText()[1..] : MainText(name)),
            (".gitignore", IgnoreText),
            (".vscode/tasks.json", ProjectTemplates.Tasks(source, library)),
            (".vscode/settings.json", ProjectTemplates.Settings),
            (".vscode/extensions.json", ProjectTemplates.Extensions),
            (".github/workflows/agni.yml", ProjectTemplates.Workflow(source, library, AgniCommandLine.Version)),
        ];
        if (!library)
        {
            files.Add((".vscode/launch.json", ProjectTemplates.Launch));
        }

        try
        {
            Directory.CreateDirectory(folder);
            foreach ((string file, string text) in files)
            {
                string path = Path.Combine(folder, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text, Utf8NoMark, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            string failure = $"The project '{name}' could not be created: {exception.Message}";
            if (input.Json)
            {
                string failed = AgniCommandLine.FailureJson(Name, "not-created", failure, ExitCodes.Failures);
                await output.WriteLineAsync(failed.AsMemory(), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await error.WriteLineAsync(failure.AsMemory(), cancellationToken).ConfigureAwait(false);
            }

            return ExitCodes.Failures;
        }

        string main = Path.Join(name, source);
        string fileList = string.Join(", ", files.Select(static file => file.File));
        string message = library
            ? $"Created the library {name} in the folder {name}: {fileList}. Build it with 'agni build {main}' and run its test with 'agni test {main}'."
            : $"Created the project {name} in the folder {name}: {fileList}. Run it with 'agni run {main}'.";
        if (input.Json)
        {
            string json = AgniCommandLine.Json(Name, w =>
            {
                w.WriteBoolean("ok", true);
                w.WriteString("status", "created");
                w.WriteString("folder", name);
                w.WriteStartArray("files");
                foreach ((string file, _) in files)
                {
                    w.WriteStringValue(file);
                }

                w.WriteEndArray();
                w.WriteNumber("exitCode", ExitCodes.Success);
            });
            await output.WriteLineAsync(json.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await output.WriteLineAsync(message.AsMemory(), cancellationToken).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static async Task<string?> LibraryNameProblemAsync(string name, CancellationToken cancellationToken)
    {
        string word = name.ToLowerInvariant();
        string start = $"{DiagnosticCodes.ProjectNameInvalid.Code}: '{name}' cannot be the name of a library, because ";
        string plain = string.Join('_', word.Split('_', StringSplitOptions.RemoveEmptyEntries));
        string hint = $" Choose another name, as in 'agni new --lib {plain}_tools'.";
        if (TokenFacts.IsKeyword(TokenFacts.WordKind(word)))
        {
            return start + $"'{word}' is a word of the Agni language and other files could not write 'use {word}'." + hint;
        }

        if (word == "main")
        {
            return start + "a program that writes 'use main' could not have its own 'fn main'." + hint;
        }

        Outcome<ReferenceCatalog> catalog = await ReferenceCatalog
            .OpenAsync(TargetProfiles.Default, SingleFileCommands.CompileRoot(), [AgniCompiler.DefaultRuntimeLibraryPath], cancellationToken)
            .ConfigureAwait(false);
        if (!catalog.Succeeded)
        {
            return null;
        }

        using ReferenceCatalog references = catalog.Value;
        LibraryIdentity? taken = references.Libraries.FirstOrDefault(library => string.Equals(library.Name, name, StringComparison.OrdinalIgnoreCase));
        if (taken is not null)
        {
            return start + $".NET already has a library named '{taken.Name}'." + hint;
        }

        return ProgramLoader.IsModuleName(name) ? null
            : start + $"other files could not write 'use {name}': module names are written lower_case_with_underscores." + hint;
    }

    private static List<string> CheckOperands(IReadOnlyList<string> operands)
    {
        var problems = new List<string>();
        if (operands.Count == 0)
        {
            problems.Add("'agni new' needs a project name, as in 'agni new shop'.");
            return problems;
        }

        if (operands.Count > 1)
        {
            string extra = string.Join(' ', operands.Skip(1).Select(static word => $"'{word}'"));
            problems.Add($"'agni new' takes one project name and nothing after it, but {extra} came after '{operands[0]}'.");
        }

        if (!ProjectFileReader.IsProjectName(operands[0]))
        {
            problems.Add($"{DiagnosticCodes.ProjectNameInvalid.Code}: '{operands[0]}' is not a project name. Start with an English letter and use only English letters, digits and underscores, at most 64 characters, as in shop.");
        }

        return problems;
    }
}
