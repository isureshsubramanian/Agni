using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.LanguageServer;

internal sealed class FileIndex
{
    private readonly Dictionary<SyntaxElement, SyntaxNode> _parents = new(ReferenceEqualityComparer.Instance);

    private readonly CheckedProgram _program;

    private readonly LibraryModule[] _libraryModules;

    public FileIndex(CheckedProgram program, CheckedFile file)
    {
        _program = program;
        File = file;
        _libraryModules = [.. PackageUses.CollectWritten(file.Tree).Select(static use => use.Name).OfType<string>()
            .Distinct(StringComparer.Ordinal).Select(LibraryModule.Find).OfType<LibraryModule>()];
        Nodes = [.. file.Tree.Root.DescendantNodesAndSelf()];
        foreach (SyntaxNode node in Nodes)
        {
            foreach (SyntaxElement child in node.Children)
            {
                _parents[child] = node;
            }
        }

        Names = [.. file.Tree.Root.DescendantTokens().Where(static token => !token.IsMissing && token.Kind is TokenKind.Name or TokenKind.TypeName)];
    }

    public CheckedFile File { get; }

    public SourceFile Source => File.Tree.File;

    public IReadOnlyList<SyntaxNode> Nodes { get; }

    public IReadOnlyList<SyntaxToken> Names { get; }

    public SyntaxNode? ParentOf(SyntaxElement element) => _parents.GetValueOrDefault(element);

    public string TextOf(SyntaxElement element) => File.Tree.TextOf(element);

    public SyntaxToken? TokenAt(int offset)
    {
        SyntaxToken? before = null;
        foreach (SyntaxToken token in File.Tree.Root.DescendantTokens())
        {
            if (token.IsMissing || token.Span.IsEmpty || token.Span.End < offset)
            {
                continue;
            }

            if (token.Span.Start > offset)
            {
                break;
            }

            if (offset < token.Span.End)
            {
                return token;
            }

            before = token;
        }

        return before;
    }

    public SyntaxToken? PackageTextAt(int offset) =>
        TokenAt(offset) is { Kind: TokenKind.TextLiteral } token
            && ParentOf(token) is { } literal && ParentOf(literal) is { Kind: SyntaxKind.UseLine } use
            && use.ChildTokens().Any(word => word.Kind == TokenKind.Name && TextOf(word) == "package")
            ? token : null;

    public Symbol? Resolve(SyntaxToken token)
    {
        string name = TextOf(token);
        for (SyntaxNode? node = ParentOf(token); node is not null; node = ParentOf(node))
        {
            if (File.LetPatternSymbols.TryGetValue(node, out IReadOnlyList<Symbol?>? parts)
                && parts.FirstOrDefault(part => part?.NameSpan == token.Span) is { } named)
            {
                return named;
            }

            if (node.Kind == SyntaxKind.Argument && IsLabel(node, token))
            {
                return Labelled(node, name);
            }

            if (File.SymbolOf(node) is { } symbol && IsNamed(symbol, name)
                && (!ReferenceEquals(symbol.Declaration, node) || symbol.NameSpan == token.Span))
            {
                return symbol;
            }

            if (Stops(node.Kind))
            {
                break;
            }
        }

        return token.Kind == TokenKind.TypeName && HandleQualificationOf(token) is null ? TypeNamed(File, name) : null;
    }

    public IEnumerable<LibraryModule> LibraryModules => _libraryModules;

    public LibraryModule? HandleModuleOf(SyntaxToken token) =>
        token.Kind == TokenKind.Name && Resolve(token) is null
            ? _libraryModules.FirstOrDefault(library => library.Name == TextOf(token)) : null;

    public (LibraryModule Library, SyntaxToken Module)? HandleQualificationOf(SyntaxToken token)
    {
        SyntaxNode? parent = ParentOf(token);
        SyntaxToken? module = parent?.Kind switch
        {
            SyntaxKind.TypeReference when parent.ChildToken(TokenKind.Dot) is not null => parent.FirstToken,
            SyntaxKind.LibraryBlockExpression => new LibraryBlockSyntax(parent).Module,
            SyntaxKind.FieldAccessExpression when parent.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } receiver => receiver.FirstToken,
            SyntaxKind.NameExpression when ParentOf(parent) is { Kind: SyntaxKind.FieldAccessExpression } field
                && ReferenceEquals(field.ChildNodes().FirstOrDefault(), parent) => token,
            _ => null,
        };
        return module is not null && HandleModuleOf(module) is { } library ? (library, module) : null;
    }

    public CheckedFile? ModuleOf(SyntaxToken token)
    {
        string name = TextOf(token);
        return token.Kind == TokenKind.Name && Imports().Contains(name, StringComparer.Ordinal) ? _program.Files.GetValueOrDefault(name) : null;
    }

    public IEnumerable<string> Imports() => File.Tree.Root.ChildNodes()
        .Where(static node => node.Kind is SyntaxKind.UseLine or SyntaxKind.RefinesLine)
        .Select(static node => node.ChildTokens().FirstOrDefault(static token => token is { Kind: TokenKind.Name, IsMissing: false }))
        .OfType<SyntaxToken>()
        .Select(TextOf);

    public (SourceFile File, TextSpan Span)? DeclarationOf(Symbol symbol)
    {
        SourceFile? file = symbol.Declaration is { } declaration ? _program.FileOf(declaration)?.Tree.File : null;
        return file is not null && Path.IsPathFullyQualified(file.Path) && symbol.NameSpan.End <= file.Text.Length ? (file, symbol.NameSpan) : null;
    }

    public SyntaxNode? TypedNodeAt(SyntaxToken token)
    {
        for (SyntaxNode? node = ParentOf(token); node is not null && !Stops(node.Kind); node = ParentOf(node))
        {
            if (File.HasType(node))
            {
                return node;
            }
        }

        return null;
    }

    public static Symbol? TypeNamed(CheckedFile file, string name) =>
        (Symbol?)file.DataTypes.FirstOrDefault(type => type.Name == name)
        ?? (Symbol?)file.RangeTypes.FirstOrDefault(type => type.Name == name)
        ?? file.Interfaces.FirstOrDefault(type => type.Name == name);

    private Symbol? Labelled(SyntaxNode argument, string name)
    {
        for (SyntaxNode? node = ParentOf(argument); node is not null && !Stops(node.Kind); node = ParentOf(node))
        {
            if (node.Kind == SyntaxKind.CallExpression)
            {
                return File.SymbolOf(node) switch
                {
                    FunctionSymbol function => function.Parameters.FirstOrDefault(parameter => parameter.Name == name),
                    CaseSymbol made => made.FindField(name),
                    DataTypeSymbol { Cases: [var only] } => only.FindField(name),
                    _ => null,
                };
            }
        }

        return null;
    }

    private static bool IsLabel(SyntaxNode argument, SyntaxToken token) =>
        argument.ChildTokens().Take(2).ToArray() is [var first, { Kind: TokenKind.Colon }] && ReferenceEquals(first, token);

    private static bool IsNamed(Symbol symbol, string name) =>
        symbol.Name == name || symbol.Name.StartsWith(name + "<", StringComparison.Ordinal);

    private static bool Stops(SyntaxKind kind) => kind is SyntaxKind.File or SyntaxKind.Block or SyntaxKind.LetStatement or SyntaxKind.VarStatement
        or SyntaxKind.AssignmentStatement or SyntaxKind.ReturnStatement or SyntaxKind.ExpressionStatement or SyntaxKind.ForStatement
        or SyntaxKind.WhileStatement or SyntaxKind.AssertStatement or SyntaxKind.YieldStatement or SyntaxKind.WithStatement
        or SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration or SyntaxKind.Promise or SyntaxKind.LoopPromise;
}
