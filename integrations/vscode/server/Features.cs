using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal static class Features
{
    private const int EventItem = 24;

    public static object? Hover(FileIndex index, int offset)
    {
        if (index.TokenAt(offset) is not { } token)
        {
            return null;
        }

        string? text = null;
        if (token.Kind is TokenKind.Name or TokenKind.TypeName)
        {
            text = LibraryHover(index, token) is { } library ? "```agni\n" + library + "\n```"
                : index.Resolve(token) is { } symbol ? Describe.Markdown(index, symbol)
                : index.ModuleOf(token) is { } module ? "```agni\nuse " + module.ModuleName + "\n```" : null;
        }

        if (text is null && index.PackageTextAt(offset) is not null
            && index.TextOf(token) is ['"', .. var package, '"'] && LibraryModule.Find(package) is { } imported)
        {
            text = "```agni\nuse package \"" + imported.Package + "\"\n```\n\n" + imported.Library.Declaration.Subject;
        }

        if (text is null && token.Kind is TokenKind.Name or TokenKind.ResultKeyword or TokenKind.ValueKeyword
            && index.TypedNodeAt(token) is { } node && index.File.TypeOf(node) is { IsError: false } type)
        {
            text = "```agni\n" + index.TextOf(token) + ": " + type + "\n```";
        }

        return text is null ? null : new { contents = new { kind = "markdown", value = text }, range = Places.Of(index.Source, token.Span) };
    }

    private static string? LibraryHover(FileIndex index, SyntaxToken token)
    {
        if (index.HandleQualificationOf(token) is not { } qualified)
        {
            return null;
        }

        LibraryModule module = qualified.Library;
        HandleLibrary library = module.Library;
        if (ReferenceEquals(token, qualified.Module))
        {
            return "use package \"" + module.Package + "\"";
        }

        string name = index.TextOf(token);
        return index.ParentOf(token)?.Kind switch
        {
            SyntaxKind.TypeReference when module.HoldsTypes && (name == library.Declaration.HandleName || name == library.Declaration.ErrorName) =>
                library.Declaration.ModuleName + "." + name,
            SyntaxKind.FieldAccessExpression when module.Open is { } open && name == open.Name => Describe.LibraryOpen(module, open),
            SyntaxKind.LibraryBlockExpression when module.HoldsTypes && name == library.Declaration.BlockName => Describe.LibraryBlock(library),
            _ => null,
        };
    }

    public static Place? Definition(Workspace workspace, FileIndex index, int offset)
    {
        if (index.TokenAt(offset) is not { } token || index.HandleQualificationOf(token) is not null)
        {
            return null;
        }

        if (index.Resolve(token) is { } symbol)
        {
            return index.DeclarationOf(symbol) is { } place ? PlaceOf(workspace, place.File, place.Span) : null;
        }

        return index.ModuleOf(token) is { } module && Path.IsPathFullyQualified(module.Tree.File.Path)
            ? PlaceOf(workspace, module.Tree.File, new TextSpan(0, 0)) : null;
    }

    public static async Task<IReadOnlyList<Place>> ReferencesAsync(
        Workspace workspace, Analysis analysis, int offset, bool withDeclaration, CancellationToken cancellationToken)
    {
        if (analysis.Entry is not { } index || index.TokenAt(offset) is not { } token || index.Resolve(token) is not { } symbol
            || index.DeclarationOf(symbol) is not { } declared)
        {
            return [];
        }

        IReadOnlyList<Analysis> users = symbol is LocalSymbol ? [] : await workspace.UsersOfAsync(declared.File.Path, cancellationToken).ConfigureAwait(false);
        string name = index.TextOf(token);
        var seen = new HashSet<(string, int)>();
        var places = new List<Place>();
        foreach (Analysis program in users.Prepend(analysis))
        {
            foreach (CheckedFile file in program.Program!.Files.Values.Where(static file => Path.IsPathFullyQualified(file.Tree.File.Path)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                FileIndex names = program.IndexOf(file);
                foreach (SyntaxToken use in names.Names)
                {
                    if (names.TextOf(use) != name || names.Resolve(use) is not { } found || names.DeclarationOf(found) is not { } place
                        || !Places.Same(place.File.Path, declared.File.Path) || place.Span != declared.Span)
                    {
                        continue;
                    }

                    bool isDeclaration = Places.Same(names.Source.Path, declared.File.Path) && use.Span == declared.Span;
                    if ((withDeclaration || !isDeclaration) && seen.Add((names.Source.Path, use.Span.Start)))
                    {
                        places.Add(PlaceOf(workspace, names.Source, use.Span));
                    }
                }
            }
        }

        return places;
    }

    public static IReadOnlyList<object> Outline(FileIndex index) => [.. index.File.Tree.Root.ChildNodes().Select(node => Entry(index, node)).OfType<object>()];

    public static IReadOnlyList<object> Lenses(Analysis analysis, FileIndex index, string uri)
    {
        var lenses = new List<object>();
        bool verifies = false;
        string[] titles = [.. analysis.Program!.Files.Values.SelectMany(static file => file.Tests).Select(static test => test.Name)];
        foreach (SyntaxNode node in index.File.Tree.Root.ChildNodes().Where(static node => node.Kind is SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration))
        {
            Range range = Places.Of(index.Source, new TextSpan(node.Span.Start, 0));
            if (node.Kind == SyntaxKind.TestDeclaration)
            {
                if (TitleOf(index, node) is { Length: > 0 } title && title[0] != '-')
                {
                    bool alone = titles.Count(other => other.Contains(title, StringComparison.Ordinal)) <= 1;
                    lenses.Add(Lens(range, alone ? "Run test" : "Run tests with this name", "agni.test", uri, title));
                }

                continue;
            }

            if (index.File.Main is { } main && ReferenceEquals(main.Declaration, node))
            {
                lenses.Add(Lens(range, "Run", "agni.run", uri));
            }

            if (!verifies && node.DescendantNodesAndSelf().Any(static part => part.Kind is SyntaxKind.Promise or SyntaxKind.LoopPromise))
            {
                verifies = true;
                lenses.Add(Lens(range, "Verify promises", "agni.verify", uri));
            }
        }

        return lenses;
    }

    public static IReadOnlyList<object> Fixes(Workspace workspace, IEnumerable<Finding> findings, SourceFile file, TextSpan range)
    {
        var actions = new List<object>();
        foreach (Finding finding in findings.Where(finding => finding.Span.Start <= range.End && range.Start <= finding.Span.End))
        {
            foreach (SuggestedFix fix in finding.Fixes)
            {
                var changes = fix.Edits
                    .GroupBy(static edit => edit.Location.File.Path, Places.Paths)
                    .ToDictionary(group => workspace.UriOf(group.Key), static group => group
                        .Select(static edit => new { range = Places.Of(edit.Location.File, edit.Location.Span), newText = edit.Replacement }).ToArray());
                actions.Add(new
                {
                    title = fix.Title,
                    kind = "quickfix",
                    diagnostics = new[] { finding.ToMessage(file) },
                    isPreferred = fix.IsMachineSafe,
                    edit = new { changes },
                });
            }
        }

        return actions;
    }

    private static object Lens(Range range, string title, string command, params object[] arguments) => new { range, command = new { title, command, arguments } };

    private static object? Entry(FileIndex index, SyntaxNode node)
    {
        int kind = KindOf(node);
        if (kind == 0)
        {
            return null;
        }

        SyntaxToken? token = node.ChildTokens().FirstOrDefault(static token => token.Kind is TokenKind.Name or TokenKind.TypeName && !token.IsMissing);
        string? name = node.Kind == SyntaxKind.TestDeclaration ? TitleOf(index, node)
            : node.Kind is SyntaxKind.ForeignDeclaration or SyntaxKind.ForeignObjectDeclaration && token is null ? "foreign"
            : token is null ? null : index.TextOf(token);
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        object[] children = [.. node.ChildNodes()
            .SelectMany(static child => KindOf(child) == 0 ? child.ChildNodes() : [child])
            .SelectMany(static child => child.Kind == SyntaxKind.FieldList ? child.ChildNodes() : [child])
            .Where(static child => child.Kind is SyntaxKind.Field or SyntaxKind.KeeperField or SyntaxKind.ChoiceCase or SyntaxKind.InterfaceMember or SyntaxKind.FunctionDeclaration)
            .Select(child => Entry(index, child)).OfType<object>()];
        Range range = Places.Of(index.Source, node.Span);
        return new { name, kind, range, selectionRange = token is null ? range : Places.Of(index.Source, token.Span), children };
    }

    private static int KindOf(SyntaxNode node) => node.Kind switch
    {
        SyntaxKind.FunctionDeclaration or SyntaxKind.LemmaDeclaration => 12,
        SyntaxKind.InterfaceMember => 6,
        SyntaxKind.TestDeclaration => EventItem,
        SyntaxKind.RecordDeclaration => 23,
        SyntaxKind.KeeperDeclaration => 5,
        SyntaxKind.ChoiceDeclaration => 10,
        SyntaxKind.ChoiceCase => 22,
        SyntaxKind.Field or SyntaxKind.KeeperField => 8,
        SyntaxKind.InterfaceDeclaration => 11,
        SyntaxKind.TypeDeclaration => 26,
        SyntaxKind.ForeignDeclaration or SyntaxKind.ForeignObjectDeclaration => 3,
        _ => 0,
    };

    private static string? TitleOf(FileIndex index, SyntaxNode test) =>
        index.File.Tests.FirstOrDefault(symbol => ReferenceEquals(symbol.Declaration, test))?.Name;

    private static Place PlaceOf(Workspace workspace, SourceFile file, TextSpan span) => new(workspace.UriOf(file.Path), Places.Of(file, span));
}
