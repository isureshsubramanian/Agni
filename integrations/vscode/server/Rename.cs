using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal static class Rename
{
    private const string EntryPoint = "main";

    public static object Start(Analysis analysis, int offset)
    {
        (FileIndex index, SyntaxToken token, _) = Subject(analysis, offset);
        return new { range = Places.Of(index.Source, token.Span), placeholder = index.TextOf(token) };
    }

    public static async Task<object> ApplyAsync(Workspace workspace, Analysis analysis, int offset, string newName, CancellationToken cancellationToken)
    {
        workspace.Forget();
        analysis = await workspace.AnalyseAsync(analysis.Document, cancellationToken).ConfigureAwait(false);
        if (analysis.Program is null)
        {
            throw new BadRequestException(analysis.Problem ?? "The file could not be read.");
        }

        (FileIndex index, SyntaxToken token, string key) = Subject(analysis, offset);
        string oldName = index.TextOf(token);
        if (newName == oldName)
        {
            return new { changes = new Dictionary<string, object>() };
        }

        List<Bindings> programs = [new Bindings(analysis)];
        Symbol? symbol = programs[0].SymbolOf(index, token);
        CheckName(newName, token.Kind, symbol is FunctionSymbol);
        string folder = Path.GetDirectoryName(analysis.Document.Path)!;
        IReadOnlyList<OpenDocument> open = workspace.Documents;
        if (symbol is not LocalSymbol)
        {
            foreach (OpenDocument document in await FilesAsync(workspace, folder, oldName, cancellationToken).ConfigureAwait(false))
            {
                if (Places.Same(document.Path, analysis.Document.Path))
                {
                    continue;
                }

                Analysis other = await workspace.AnalyseAsync(document, cancellationToken).ConfigureAwait(false);
                programs.Add(new Bindings(other.Program is null
                    ? throw new BadRequestException($"{Path.GetFileName(document.Path)} could not be read, so it is not safe to rename '{oldName}'.") : other));
            }
        }

        HashSet<string> family = Family(programs, key);
        if (programs.SelectMany(static program => program.Unlinked()).Any(family.Contains))
        {
            throw new BadRequestException(programs.Any(static program => program.Analysis.UsesPackages)
                ? $"'{oldName}' may be required by an interface from a package, so it cannot be renamed here."
                : $"'{oldName}' may be required by an interface that Agni cannot find. Fix the mistakes in the file first.");
        }

        var edits = new Dictionary<string, (SourceFile File, SortedSet<int> Starts)>(Places.Paths);
        var affected = new List<Bindings>();
        foreach (Bindings program in programs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            bool used = false;
            foreach (FileIndex file in program.Files)
            {
                foreach (SyntaxToken use in file.Names.Where(use => file.TextOf(use) == oldName && program.KeyOf(file, use) is { } found && family.Contains(found)))
                {
                    used = true;
                    if (!edits.TryGetValue(file.Source.Path, out (SourceFile File, SortedSet<int> Starts) places))
                    {
                        edits[file.Source.Path] = places = (file.Source, []);
                    }

                    places.Starts.Add(use.Span.Start);
                }
            }

            if (used)
            {
                CheckUnknown(program, oldName, token.Kind, symbol);
                affected.Add(program);
            }
        }

        Dictionary<string, string> texts = edits.ToDictionary(static edit => edit.Key, edit => Edited(edit.Value.File.Text, edit.Value.Starts, oldName.Length, newName), Places.Paths);
        await CheckMeaningAsync(open, affected, texts, oldName, newName, cancellationToken).ConfigureAwait(false);
        if (edits.Keys.Any(path => !ReferenceEquals(workspace.Find(path), open.FirstOrDefault(document => Places.Same(document.Path, path)))))
        {
            throw new BadRequestException("A file changed during the rename. Try again.");
        }

        foreach ((string path, (SourceFile file, _)) in edits.Where(edit => workspace.Find(edit.Key) is null))
        {
            if (!await Workspace.IsSavedAsync(new OpenDocument(workspace.UriOf(path), path, file), cancellationToken).ConfigureAwait(false))
            {
                throw new BadRequestException("A file changed during the rename. Try again.");
            }
        }

        return new
        {
            changes = edits.ToDictionary(edit => workspace.UriOf(edit.Key), edit => edit.Value.Starts
                .Select(start => new { range = Places.Of(edit.Value.File, new TextSpan(start, oldName.Length)), newText = newName }).ToArray()),
        };
    }

    private static async Task<IReadOnlyList<OpenDocument>> FilesAsync(Workspace workspace, string folder, string name, CancellationToken cancellationToken)
    {
        try
        {
            return await workspace.MentioningAsync(folder, name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new BadRequestException("The folder of this file cannot be read, so other uses of the name cannot be found.");
        }
    }

    private static (FileIndex Index, SyntaxToken Token, string Key) Subject(Analysis analysis, int offset)
    {
        FileIndex index = analysis.Entry!;
        if (index.TokenAt(offset) is not { Kind: TokenKind.Name or TokenKind.TypeName } token)
        {
            throw new BadRequestException("Put the cursor on a name to rename it.");
        }

        string name = index.TextOf(token);
        var bindings = new Bindings(analysis);
        if (bindings.KeyOf(index, token) is { } key)
        {
            Symbol? symbol = bindings.SymbolOf(index, token);
            if (symbol is FunctionSymbol { Name: EntryPoint, InterfaceOwner: null } main && analysis.Program!.Files.Values.Any(file => ReferenceEquals(file.Main?.Declaration, main.Declaration)))
            {
                throw new BadRequestException("'main' is where a program starts, so it cannot be renamed.");
            }

            return !bindings.IsForeign(symbol) ? (index, token, key)
                : throw new BadRequestException($"'{name}' is the name of something in C#, so it cannot be renamed here.");
        }

        throw new BadRequestException(index.ModuleOf(token) is not null
            ? $"'{name}' is the name of a file. Rename the file and its 'use' lines instead."
            : bindings.IsPackageName(token) ? $"'{name}' belongs to a package, so it cannot be renamed here."
            : index.File.HasErrors ? $"Agni cannot tell what '{name}' is. Fix the mistakes in this file first."
            : $"'{name}' is not declared in your files, so it cannot be renamed.");
    }

    private static void CheckName(string name, TokenKind kind, bool isFunction)
    {
        LexedFile lexed = Lexer.LexWithoutStatementEnds(new SourceFile("name", name));
        if (lexed.Diagnostics.Count > 0 || lexed.Tokens[0].Kind != kind || lexed.Tokens[0].Span.Length != name.Length)
        {
            throw new BadRequestException(kind == TokenKind.TypeName
                ? $"'{name}' cannot be used. This name must start with a capital letter and use only letters and digits, such as 'StockItem'."
                : $"'{name}' cannot be used. This name needs small letters, digits and single underscores, such as 'stock_item', and cannot be one of Agni's own words.");
        }

        if (isFunction && name == EntryPoint)
        {
            throw new BadRequestException("'main' is where a program starts, so nothing can be renamed to it.");
        }
    }

    private static HashSet<string> Family(IEnumerable<Bindings> programs, string key)
    {
        (string First, string Second)[] links = [.. programs.SelectMany(static program => program.Links())];
        var family = new HashSet<string>(StringComparer.Ordinal) { key };
        int before;
        do
        {
            before = family.Count;
            foreach ((string first, string second) in links)
            {
                if (family.Contains(first) || family.Contains(second))
                {
                    family.Add(first);
                    family.Add(second);
                }
            }
        }
        while (family.Count > before);
        return family;
    }

    private static void CheckUnknown(Bindings program, string name, TokenKind kind, Symbol? symbol)
    {
        foreach (FileIndex file in program.Files.Where(static file => file.File.HasErrors))
        {
            if (file.Names.FirstOrDefault(token => token.Kind == kind && file.TextOf(token) == name && program.MayBe(file, token, symbol)) is { } unknown)
            {
                throw new BadRequestException($"Agni cannot tell if '{name}' at {Shown(file.Source, unknown.Span.Start)} is the same name. "
                    + (program.Analysis.UsesPackages ? "It may belong to a package, and Rename cannot look inside packages." : "Fix the mistakes in that file first."));
            }
        }
    }

    private static string Edited(string text, IEnumerable<int> starts, int length, string name)
    {
        foreach (int start in starts.Reverse())
        {
            text = string.Concat(text.AsSpan(0, start), name, text.AsSpan(start + length));
        }

        return text;
    }

    private static async Task CheckMeaningAsync(
        IReadOnlyList<OpenDocument> open, IReadOnlyList<Bindings> programs, Dictionary<string, string> texts, string oldName, string newName, CancellationToken cancellationToken)
    {
        var trial = new Workspace();
        foreach (OpenDocument document in open)
        {
            trial.Set(document.Uri, document.Path, texts.GetValueOrDefault(document.Path) ?? document.File.Text);
        }

        foreach ((string path, string text) in texts)
        {
            if (trial.Find(path) is null)
            {
                trial.Set(Places.UriOf(path), path, text);
            }
        }

        foreach (Bindings before in programs)
        {
            OpenDocument document = before.Analysis.Document;
            Analysis analysis = await trial.AnalyseAsync(trial.Find(document.Path) ?? document, cancellationToken).ConfigureAwait(false);
            if (analysis.Program is null)
            {
                throw new BadRequestException(analysis.Problem ?? "The files could not be read.");
            }

            var after = new Bindings(analysis);
            if (NewMistake(before, after) is { } mistake)
            {
                throw new BadRequestException($"'{oldName}' cannot become '{newName}': {mistake.Message} ({Shown(mistake.Location.File, mistake.Location.Span.Start)})");
            }

            foreach ((FileIndex was, FileIndex now) in before.Files.Zip(after.Files))
            {
                for (int i = 0; i < was.Names.Count; i++)
                {
                    if (now.Names.Count != was.Names.Count || before.KeyOf(was, was.Names[i]) != after.KeyOf(now, now.Names[i]))
                    {
                        throw new BadRequestException($"'{oldName}' cannot become '{newName}': '{was.TextOf(was.Names[i])}' at {Shown(was.Source, was.Names[i].Span.Start)} would then mean something else.");
                    }
                }
            }
        }
    }

    private static Diagnostic? NewMistake(Bindings before, Bindings after)
    {
        ILookup<string, Diagnostic> old = Mistakes(before);
        return Mistakes(after).Where(group => group.Count() > old[group.Key].Count()).Select(static group => group.Last()).FirstOrDefault();
    }

    private static ILookup<string, Diagnostic> Mistakes(Bindings program) => program.Analysis.Program!.AllDiagnostics
        .Where(static diagnostic => diagnostic.Severity == Severity.Error)
        .ToLookup(static diagnostic => diagnostic.Code + " " + diagnostic.Location.File.Path + " " + diagnostic.Location.File.GetLine(diagnostic.Location.Span.Start), StringComparer.Ordinal);

    private static string Shown(SourceFile file, int offset) => Path.GetFileName(file.Path) + " line " + file.GetLine(offset);
}
