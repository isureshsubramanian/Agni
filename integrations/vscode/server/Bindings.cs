using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed class Bindings
{
    private readonly Dictionary<string, Dictionary<int, int>> _places = new(Places.Paths);

    private readonly Dictionary<SyntaxToken, CheckedFile> _qualified = new(ReferenceEqualityComparer.Instance);

    public Bindings(Analysis analysis)
    {
        Analysis = analysis;
        Files = [.. analysis.Program!.Files.Where(static file => Path.IsPathFullyQualified(file.Value.Tree.File.Path))
            .OrderBy(static file => file.Key, StringComparer.Ordinal).Select(file => analysis.IndexOf(file.Value))];
        foreach (FileIndex file in Files)
        {
            var places = new Dictionary<int, int>();
            foreach (SyntaxToken token in file.Names)
            {
                places[token.Span.Start] = places.Count;
            }

            _places[file.Source.Path] = places;
            SyntaxToken? dot = null;
            SyntaxToken? before = null;
            foreach (SyntaxToken token in file.File.Tree.Root.DescendantTokens().Where(static token => !token.IsMissing))
            {
                if (dot is not null && before is not null && file.ModuleOf(before) is { } module && file.Resolve(before) is null)
                {
                    _qualified[token] = module;
                }

                (before, dot) = token.Kind == TokenKind.Dot ? (before, token) : (token, null);
            }
        }
    }

    public Analysis Analysis { get; }

    public IReadOnlyList<FileIndex> Files { get; }

    public Symbol? SymbolOf(FileIndex file, SyntaxToken token)
    {
        Symbol? symbol = file.Resolve(token);
        if (!_qualified.TryGetValue(token, out CheckedFile? module))
        {
            return symbol;
        }

        if (symbol is not null && file.DeclarationOf(symbol) is { } place && Places.Same(place.File.Path, module.Tree.File.Path))
        {
            return symbol;
        }

        string name = file.TextOf(token);
        return FileIndex.TypeNamed(module, name) ?? module.Functions.FirstOrDefault(function => function.Name == name);
    }

    public string? KeyOf(FileIndex file, SyntaxToken token) =>
        TypeParameterOf(file, token) is { } parameter ? KeyAt(file.Source.Path, parameter.Span.Start)
        : SymbolOf(file, token) is { } symbol ? KeyOf(file, symbol) : null;

    public bool IsForeign(Symbol? symbol)
    {
        if (symbol?.Declaration is not { } declaration || Analysis.Program!.FileOf(declaration) is not { } owner)
        {
            return false;
        }

        FileIndex file = Analysis.IndexOf(owner);
        for (SyntaxNode? node = declaration; node is not null; node = file.ParentOf(node))
        {
            if (node.Kind is SyntaxKind.ForeignDeclaration or SyntaxKind.ForeignObjectDeclaration)
            {
                return true;
            }
        }

        return false;
    }

    public IEnumerable<(string First, string Second)> Links()
    {
        foreach (FileIndex file in Files)
        {
            foreach (ProvidedMember provided in file.File.DataTypes.SelectMany(static type => type.Conformances).SelectMany(static conformance => conformance.Members))
            {
                foreach ((string, string) link in Links(file, provided.Member, provided.Implementation.Function))
                {
                    yield return link;
                }
            }

            if (file.File.Tree.Root.ChildNode(SyntaxKind.RefinesLine)?.ChildTokens().FirstOrDefault(static token => token is { Kind: TokenKind.Name, IsMissing: false }) is not { } target
                || !Analysis.Program!.Files.TryGetValue(file.TextOf(target), out CheckedFile? simple))
            {
                continue;
            }

            foreach (FunctionSymbol function in file.File.Functions.Where(static function => function.IsPublic))
            {
                if (simple.Functions.FirstOrDefault(other => other.IsPublic && other.Name == function.Name) is { } wanted)
                {
                    foreach ((string, string) link in Links(file, wanted, function))
                    {
                        yield return link;
                    }
                }
            }
        }
    }

    private IEnumerable<(string First, string Second)> Links(FileIndex file, FunctionSymbol first, FunctionSymbol second)
    {
        foreach ((Symbol one, Symbol other) in first.Parameters.Zip<Symbol, Symbol>(second.Parameters).Prepend((first, second)))
        {
            if (one.Name == other.Name && KeyOf(file, one) is { } key && KeyOf(file, other) is { } linked)
            {
                yield return (key, linked);
            }
        }
    }

    private string? KeyOf(FileIndex file, Symbol symbol) => file.DeclarationOf(symbol) is { } place ? KeyAt(place.File.Path, place.Span.Start) : null;

    private string? KeyAt(string path, int start) => _places.TryGetValue(path, out Dictionary<int, int>? places) && places.TryGetValue(start, out int place)
        ? (OperatingSystem.IsLinux() ? path : path.ToUpperInvariant()) + "#" + place.ToString(CultureInfo.InvariantCulture) : null;

    private static SyntaxToken? TypeParameterOf(FileIndex file, SyntaxToken token)
    {
        if (token.Kind != TokenKind.TypeName)
        {
            return null;
        }

        string name = file.TextOf(token);
        for (SyntaxNode? node = file.ParentOf(token); node is not null; node = file.ParentOf(node))
        {
            if (node.ChildNode(SyntaxKind.GenericParameterList)?.ChildNodes().Select(static parameter => parameter.FirstToken)
                .FirstOrDefault(first => first.Kind == TokenKind.TypeName && file.TextOf(first) == name) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
