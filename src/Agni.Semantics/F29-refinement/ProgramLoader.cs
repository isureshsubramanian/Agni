using System.Collections.ObjectModel;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class CheckedProgram
{
    internal CheckedProgram(CheckedFile entryFile, Dictionary<string, CheckedFile> files)
    {
        EntryFile = entryFile;
        Files = new ReadOnlyDictionary<string, CheckedFile>(files);
    }

    public CheckedFile EntryFile { get; }

    public IReadOnlyDictionary<string, CheckedFile> Files { get; }

    public IEnumerable<Diagnostic> AllDiagnostics => Files.Values.SelectMany(file => file.AllDiagnostics);

    public bool HasErrors => Files.Values.Any(file => file.HasErrors);
}

public static class ProgramLoader
{
    public static async Task<CheckedProgram> LoadAsync(string entryPath, CancellationToken cancellationToken, ReferenceSet? references = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        string path = Path.GetFullPath(entryPath);
        string folder = Path.GetDirectoryName(path)!;
        string entryName = Path.GetFileNameWithoutExtension(path);
        var checkedFiles = new Dictionary<string, CheckedFile>(StringComparer.Ordinal);
        var declarations = new Dictionary<SyntaxNode, CheckedFile>(ReferenceEqualityComparer.Instance);
        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<PendingModule>();

        async Task PushAsync(string name, string filePath, CancellationToken token)
        {
            string text = await File.ReadAllTextAsync(filePath, token).ConfigureAwait(false);
            SyntaxTree tree = Parser.Parse(new SourceFile(filePath, text));
            active.Add(name, stack.Count);
            stack.Add(new PendingModule(name, tree));
        }

        await PushAsync(entryName, path, cancellationToken).ConfigureAwait(false);
        while (stack.Count > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            PendingModule current = stack[^1];
            if (current.Dependency is { } dependency)
            {
                current.Imports[dependency] = checkedFiles[dependency];
                current.Dependency = null;
            }

            if (current.NextUse == current.Uses.Length)
            {
                CheckedFile file = Checker.Run(current.Tree, references, new ModuleScope(current.Imports, declarations));
                file.ModuleName = current.Name;
                file.Diagnostics = [.. current.Diagnostics, .. file.Diagnostics];
                checkedFiles.Add(current.Name, file);
                foreach (SyntaxNode node in current.Tree.Root.DescendantNodesAndSelf())
                {
                    declarations.Add(node, file);
                }

                active.Remove(current.Name);
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            SyntaxNode use = current.Uses[current.NextUse++];
            if (TreeReader.NameToken(use) is not { IsMissing: false } token
                || use.ChildNodes().Any() || current.Imports.ContainsKey(current.Tree.TextOf(token)))
            {
                continue;
            }

            string name = current.Tree.TextOf(token);
            current.Imports.Add(name, null);
            if (current.Tree.Diagnostics.Any(d => d.Severity == Severity.Error
                && use.Span.Start <= d.Location.Span.Start && d.Location.Span.Start <= use.Span.End))
            {
                continue;
            }

            if (!char.IsAsciiLetterLower(name[0]) || name.Any(char.IsAsciiLetterUpper)
                || name.EndsWith('_') || name.Contains("__", StringComparison.Ordinal))
            {
                current.Report(DiagnosticCodes.NameStyle, token.Span, "Module names are written lower_case_with_underscores.",
                    "Remove this 'use' line and use the lowercase file name", use.Span);
            }
            else if (active.TryGetValue(name, out int start))
            {
                string circle = string.Join(" -> ", stack.Skip(start).Select(module => module.Name).Append(name));
                current.Report(DiagnosticCodes.ModuleUseCircle, token.Span, $"These 'use' lines form a circle: {circle}.",
                    "Remove a 'use' line in the circle", use.Span);
            }
            else if (checkedFiles.TryGetValue(name, out CheckedFile? imported))
            {
                current.Imports[name] = imported;
            }
            else
            {
                string importedPath = Path.Combine(folder, name + ".agni");
                if (File.Exists(importedPath))
                {
                    current.Dependency = name;
                    await PushAsync(name, importedPath, cancellationToken).ConfigureAwait(false);
                }
                else if (!ProofCode.IsProofFile(current.Tree.File.Path) && File.Exists(Path.Combine(folder, name + ProofCode.ProofFileEnding)))
                {
                    current.Report(DiagnosticCodes.DependsOnProofFile, token.Span,
                        $"'{name}' is the proof file {name}.proof.agni; code that runs and carries promises cannot depend on proof-only code.",
                        "Remove the 'use' line", use.Span);
                }
                else
                {
                    current.Report(DiagnosticCodes.ModuleFileMissing, token.Span, $"There is no file {name}.agni next to this file.",
                        $"Remove the 'use' line if {name}.agni is unnecessary", use.Span);
                }
            }
        }

        CheckedFile entry = checkedFiles[entryName];
        CheckMainDeclarations(checkedFiles.Values.Prepend(entry).Distinct());
        return new CheckedProgram(entry, checkedFiles);
    }

    private static void CheckMainDeclarations(IEnumerable<CheckedFile> files)
    {
        SourceLocation? first = null;
        foreach (CheckedFile file in files)
        {
            if (file.Main is not { } main || ProofCode.IsProofFile(file.Tree.File.Path))
            {
                continue;
            }

            var location = new SourceLocation(file.Tree.File, main.NameSpan);
            if (first is null)
            {
                first = location;
                continue;
            }

            file.Diagnostics = [.. file.Diagnostics, new Diagnostic(DiagnosticCodes.FunctionDeclaredTwice.Code, Severity.Error,
                "A program can have only one 'main'; another file already declares it.", location,
                [new RelatedLocation(first, "the first 'main' is here")],
                [new SuggestedFix("Remove this 'main' declaration",
                    [new TextEdit(new SourceLocation(file.Tree.File, main.Declaration!.Span), string.Empty)], isMachineSafe: false)])];
        }
    }

    private sealed class PendingModule(string name, SyntaxTree tree)
    {
        public string Name { get; } = name;

        public SyntaxTree Tree { get; } = tree;

        public SyntaxNode[] Uses { get; } = [.. tree.Root.ChildNodes().Where(node => node.Kind == SyntaxKind.UseLine)];

        public Dictionary<string, CheckedFile?> Imports { get; } = new(StringComparer.Ordinal);

        public List<Diagnostic> Diagnostics { get; } = [];

        public int NextUse { get; set; }

        public string? Dependency { get; set; }

        public void Report(DiagnosticCodeInfo code, TextSpan span, string message, string fix, TextSpan removal)
        {
            SourceFile source = Tree.File;
            Diagnostics.Add(new Diagnostic(code.Code, Severity.Error, message, new SourceLocation(source, span),
                fixes: [new SuggestedFix(fix, [new TextEdit(new SourceLocation(source, removal), string.Empty)], isMachineSafe: false)]));
        }
    }
}
