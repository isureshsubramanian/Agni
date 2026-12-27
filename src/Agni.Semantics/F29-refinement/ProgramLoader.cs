using System.Collections.ObjectModel;
using Agni.Diagnostics;
using Agni.Metadata;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class CheckedProgram
{
    private readonly IReadOnlyDictionary<SyntaxNode, CheckedFile> _declarations;

    internal CheckedProgram(CheckedFile entryFile, Dictionary<string, CheckedFile> files, Dictionary<SyntaxNode, CheckedFile> declarations)
    {
        EntryFile = entryFile;
        _declarations = declarations;
        Files = new ReadOnlyDictionary<string, CheckedFile>(files);
    }

    public IReadOnlyDictionary<string, PackageContractModule> Contracts { get; internal init; } = new Dictionary<string, PackageContractModule>();

    public CheckedFile EntryFile { get; }

    public IReadOnlyDictionary<string, CheckedFile> Files { get; }

    public IEnumerable<Diagnostic> AllDiagnostics => Files.Values.SelectMany(file => file.AllDiagnostics);

    public bool HasErrors => Files.Values.Any(file => file.HasErrors);

    public CheckedFile? FileOf(SyntaxNode node) => _declarations.GetValueOrDefault(node);
}

public static class ProgramLoader
{
    public static string ModuleNameFor(string path) =>
        string.Concat((Path.GetFileNameWithoutExtension(path) ?? string.Empty).Select(static c => char.IsControl(c) ? '?' : c));

    public static Task<CheckedProgram> LoadAsync(string entryPath, CancellationToken cancellationToken, ReferenceSet? references = null, LibrarySettings? database = null) =>
        LoadAsync(entryPath, entryText: null, cancellationToken, references, database: database);

    public static async Task<CheckedProgram> LoadAsync(string entryPath, string? entryText, CancellationToken cancellationToken, ReferenceSet? references = null,
        IReadOnlyList<PackageContractModule>? contracts = null, IReadOnlyDictionary<string, string>? sources = null, LibrarySettings? database = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entryPath);
        string path = ShownPaths.ExistingPath(entryPath);
        string folder = Path.GetDirectoryName(path)!;
        string entryName = ModuleNameFor(path);
        var checkedFiles = new Dictionary<string, CheckedFile>(StringComparer.Ordinal);
        var declarations = new Dictionary<SyntaxNode, CheckedFile>(ReferenceEqualityComparer.Instance);
        var contractModules = new Dictionary<string, PackageContractModule>(StringComparer.Ordinal);
        foreach (PackageContractModule contract in contracts ?? [])
        {
            cancellationToken.ThrowIfCancellationRequested();
            string name = PackageContractModule.ModuleName(contract.Alias);
            SyntaxTree tree = Parser.ParseSource(new SourceFile($"package {contract.Package} {contract.Version}", contract.Source), cancellationToken);
            var imports = new Dictionary<string, CheckedFile?>(StringComparer.Ordinal);
            foreach ((string qualifier, string used) in contract.Imports)
            {
                if (checkedFiles.TryGetValue(PackageContractModule.ModuleName(used), out CheckedFile? dependency))
                {
                    imports[qualifier] = dependency;
                }
            }

            CheckedFile file = Checker.Run(tree, references, new ModuleScope(imports, declarations, null), database, cancellationToken);
            file.ModuleName = name;
            file.PackageContract = contract;
            checkedFiles.Add(name, file);
            contractModules.Add(name, contract);
            foreach (SyntaxNode node in tree.Root.DescendantNodesAndSelf())
            {
                cancellationToken.ThrowIfCancellationRequested();
                declarations.Add(node, file);
            }
        }

        var active = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new List<PendingModule>();

        async Task PushAsync(string name, string filePath, CancellationToken token, string? sourceText = null, string? typedPath = null)
        {
            string text;
            try
            {
                byte[] bytes = sourceText is null ? await File.ReadAllBytesAsync(filePath, token).ConfigureAwait(false) : [];
                int start = bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) ? 3 : 0;
                text = sourceText ?? new System.Text.UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start);
            }
            catch (System.Text.DecoderFallbackException failure)
            {
                throw new IOException($"The file '{ShownPaths.Slashes(filePath)}' is not valid UTF-8.", failure);
            }
            SyntaxTree tree = Parser.ParseSource(new SourceFile(filePath, text) { TypedPath = typedPath }, token);
            active.Add(name, stack.Count);
            stack.Add(new PendingModule(name, tree));
        }

        string entryFile = entryText is null ? path
            : OperatingSystem.IsWindows() && sources is null && File.Exists(entryPath) ? ShownPaths.AsGiven(entryPath, path)
            : entryPath;
        await PushAsync(entryName, entryFile, cancellationToken, entryText, entryPath).ConfigureAwait(false);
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
                foreach (PackageUse packageUse in PackageUses.Collect(current.Tree).DistinctBy(static use => use.Name, StringComparer.OrdinalIgnoreCase))
                {
                    PackageContractModule? contract = contracts?.FirstOrDefault(c => string.Equals(c.Package, packageUse.Name, StringComparison.OrdinalIgnoreCase));
                    if (contract is not null && !current.Imports.TryAdd(contract.Alias, checkedFiles[PackageContractModule.ModuleName(contract.Alias)]))
                    {
                        current.Report(DiagnosticCodes.LibraryImportInvalid, packageUse.Location.Span,
                            $"The library alias '{contract.Alias}' conflicts with another import.", "Remove one of these imports", packageUse.Location.Span);
                    }
                }

                CheckedFile file = await DeepWork.RunAsync(
                    () => entryText is not null && current.Name == entryName && current.Imports.Count == 0 && current.Uses.All(use => use.ChildNodes().Any())
                        ? Checker.CheckAndValidateFixes(current.Tree, references, cancellationToken, database)
                        : Checker.Run(current.Tree, references, new ModuleScope(current.Imports, declarations, current.Refines), database, cancellationToken),
                    cancellationToken).ConfigureAwait(false);
                file.ModuleName = current.Name;
                file.Diagnostics = [.. current.Diagnostics, .. file.Diagnostics];
                checkedFiles.Add(current.Name, file);
                foreach (SyntaxNode node in current.Tree.Root.DescendantNodesAndSelf())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    declarations.Add(node, file);
                }

                active.Remove(current.Name);
                stack.RemoveAt(stack.Count - 1);
                continue;
            }

            SyntaxNode use = current.Uses[current.NextUse++];
            bool refines = use.Kind == SyntaxKind.RefinesLine;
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

            string keyword = refines ? "refines" : "use";
            if (!IsModuleName(name))
            {
                current.Report(DiagnosticCodes.NameStyle, token.Span, "Module names are written lower_case_with_underscores.",
                    $"Remove this '{keyword}' line and use the lowercase file name", use.Span);
            }
            else if (refines && (name == current.Name || ProofCode.IsProofFile(current.Tree.File.Path)))
            {
                current.Report(DiagnosticCodes.InvalidRefinementTarget, token.Span,
                    name == current.Name ? "A module cannot refine itself." : "A proof file cannot refine a module.",
                    "Remove the 'refines' line", use.Span);
            }
            else if (active.TryGetValue(name, out int start))
            {
                if (refines && stack[start].Refines is not null)
                {
                    current.Report(DiagnosticCodes.InvalidRefinementTarget, token.Span,
                        $"'{name}' already refines another module, so it cannot be refined.",
                        "Remove the 'refines' line", use.Span);
                }
                else
                {
                    string circle = string.Join(" -> ", stack.Skip(start).Select(module => module.Name).Append(name));
                    current.Report(DiagnosticCodes.ModuleUseCircle, token.Span, $"These module dependencies form a circle: {circle}.",
                        $"Remove the '{keyword}' line or another dependency in the circle", use.Span);
                }
            }
            else if (checkedFiles.TryGetValue(name, out CheckedFile? imported))
            {
                current.Imports[name] = imported;
            }
            else
            {
                string importedPath = Path.Combine(folder, name + ".agni");
                if (sources is not null && sources.TryGetValue(name + ".agni", out string? packed))
                {
                    current.Dependency = name;
                    await PushAsync(name, importedPath, cancellationToken, packed).ConfigureAwait(false);
                }
                else if (sources is null && File.Exists(importedPath))
                {
                    current.Dependency = name;
                    await PushAsync(name, importedPath, cancellationToken).ConfigureAwait(false);
                }
                else if (sources is null && (refines || !ProofCode.IsProofFile(current.Tree.File.Path)) && File.Exists(Path.Combine(folder, name + ProofCode.ProofFileEnding)))
                {
                    current.Report(refines ? DiagnosticCodes.InvalidRefinementTarget : DiagnosticCodes.DependsOnProofFile, token.Span,
                        $"'{name}' is the proof file {name}.proof.agni; code that runs and carries promises cannot depend on proof-only code.",
                        $"Remove the '{keyword}' line", use.Span);
                }
                else
                {
                    current.Report(DiagnosticCodes.ModuleFileMissing, token.Span, $"There is no file {name}.agni next to this file.",
                        $"Remove the '{keyword}' line if {name}.agni is unnecessary", use.Span);
                }
            }
        }

        CheckedFile entry = checkedFiles[entryName];
        CheckMainDeclarations(checkedFiles.Values.Prepend(entry).Distinct());
        ParallelInterfaces.Check(checkedFiles.Values, cancellationToken);
        KeeperInterfaces.Check(checkedFiles.Values, cancellationToken);
        OpeningConflicts.Check(checkedFiles.Values);
        return new CheckedProgram(entry, checkedFiles, declarations) { Contracts = contractModules };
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

        public SyntaxNode[] Uses { get; } = [.. tree.Root.ChildNodes().Where(node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine)];

        public SyntaxNode? Refines { get; } = tree.Root.ChildNodes().FirstOrDefault(node => node.Kind == SyntaxKind.RefinesLine);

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

    public static bool IsModuleName(string name) =>
        !string.IsNullOrEmpty(name) && char.IsAsciiLetterLower(name[0]) && !name.Any(char.IsAsciiLetterUpper)
        && !name.EndsWith('_') && !name.Contains("__", StringComparison.Ordinal);
}
