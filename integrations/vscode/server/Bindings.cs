using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed class Bindings
{
    private readonly Dictionary<string, Dictionary<int, int>> _places = new(Places.Paths);

    private readonly Dictionary<SyntaxToken, CheckedFile> _qualified = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<SyntaxToken> _packageNames = new(ReferenceEqualityComparer.Instance);

    private readonly HashSet<SyntaxToken> _members = new(ReferenceEqualityComparer.Instance);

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
            HashSet<string> packages = [.. PackageUses.Collect(file.File.Tree).Select(static use => use.Name?.ToLowerInvariant()).OfType<string>()];
            SyntaxToken? dot = null;
            SyntaxToken? before = null;
            foreach (SyntaxToken token in file.File.Tree.Root.DescendantTokens().Where(static token => !token.IsMissing))
            {
                if (token.Kind is TokenKind.Name or TokenKind.TypeName && file.HandleQualificationOf(token) is not null)
                {
                    _packageNames.Add(token);
                }
                else if (dot is not null && before is not null && file.ModuleOf(before) is { } module && file.Resolve(before) is null)
                {
                    _qualified[token] = module;
                }

                if (dot is not null)
                {
                    _members.Add(token);
                    if (before is { Kind: TokenKind.Name } && packages.Contains(file.TextOf(before)) && file.Resolve(before) is null)
                    {
                        _packageNames.Add(token);
                    }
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
        _packageNames.Contains(token) ? null
        : TypeParameterOf(file, token) is { } parameter ? KeyAt(file.Source.Path, parameter.Span.Start)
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

    public bool IsPackageName(SyntaxToken token) => _packageNames.Contains(token);

    public bool MayBe(FileIndex file, SyntaxToken token, Symbol? symbol)
    {
        if (KeyOf(file, token) is not null || file.ModuleOf(token) is not null || _packageNames.Contains(token))
        {
            return false;
        }

        bool isLabel = file.ParentOf(token) is { Kind: SyntaxKind.Argument } argument
            && argument.ChildTokens().Take(2).ToArray() is [var first, { Kind: TokenKind.Colon }] && ReferenceEquals(first, token);
        return symbol switch
        {
            LocalSymbol => !isLabel && !_members.Contains(token),
            ParameterSymbol => !_members.Contains(token) && !(isLabel && IsInPackageCall(file, token)),
            FunctionSymbol => !isLabel,
            _ => !(isLabel && IsInPackageCall(file, token)),
        };
    }

    public IEnumerable<string> Unlinked()
    {
        foreach (FileIndex file in Files)
        {
            foreach (DataTypeSymbol type in file.File.DataTypes)
            {
                if (type.Declaration?.ChildNode(SyntaxKind.ProvidedInterfaces) is not { } list || new ProvidedInterfacesSyntax(list).Types.Count() <= type.Conformances.Count)
                {
                    continue;
                }

                HashSet<string> linked = [.. type.Conformances.SelectMany(static conformance => conformance.Members).Select(static member => member.Implementation.Function.Name)];
                foreach (Symbol symbol in type.Members.Select(static member => member.Function).Where(function => !linked.Contains(function.Name))
                    .SelectMany(static function => function.Parameters.Prepend<Symbol>(function)))
                {
                    if (KeyOf(file, symbol) is { } key)
                    {
                        yield return key;
                    }
                }
            }
        }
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

    private bool IsInPackageCall(FileIndex file, SyntaxToken label)
    {
        SyntaxNode? list = file.ParentOf(file.ParentOf(label)!);
        return list is not null && file.ParentOf(list) is { } call
            && call.DescendantTokens().LastOrDefault(token => !token.IsMissing && token.Span.End <= list.Span.Start) is { } name && _packageNames.Contains(name);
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
