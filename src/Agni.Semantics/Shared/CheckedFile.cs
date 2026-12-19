using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class CheckedFile
{
    private readonly Dictionary<SyntaxNode, AgniType> _types;
    private readonly Dictionary<SyntaxNode, Symbol> _symbols;

    public CheckedFile(
        SyntaxTree tree,
        IReadOnlyList<FunctionSymbol> functions,
        IReadOnlyList<TestSymbol> tests,
        IReadOnlyDictionary<SyntaxNode, AgniType> types,
        IReadOnlyDictionary<SyntaxNode, Symbol> symbols,
        IReadOnlyList<Diagnostic> diagnostics)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(functions);
        ArgumentNullException.ThrowIfNull(tests);
        ArgumentNullException.ThrowIfNull(types);
        ArgumentNullException.ThrowIfNull(symbols);
        ArgumentNullException.ThrowIfNull(diagnostics);
        Tree = tree;
        Functions = [.. functions];
        Tests = [.. tests];
        _types = new Dictionary<SyntaxNode, AgniType>(types, ReferenceEqualityComparer.Instance);
        _symbols = new Dictionary<SyntaxNode, Symbol>(symbols, ReferenceEqualityComparer.Instance);
        Diagnostics = [.. diagnostics];
        Main = Functions.FirstOrDefault(f => string.Equals(f.Name, "main", StringComparison.Ordinal));
    }

    public IReadOnlyList<DataTypeSymbol> DataTypes { get; internal set; } = [];

    public SyntaxTree Tree { get; }

    public IReadOnlyList<FunctionSymbol> Functions { get; }

    public IReadOnlyList<TestSymbol> Tests { get; }

    public FunctionSymbol? Main { get; }

    public IReadOnlyList<ForeignBinding> Bindings { get; init; } = [];

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    public bool HasErrors =>
        Diagnostics.Any(d => d.Severity == Severity.Error) || Tree.Diagnostics.Any(d => d.Severity == Severity.Error);

    public IEnumerable<Diagnostic> AllDiagnostics => Tree.Diagnostics.Concat(Diagnostics);

    public AgniType TypeOf(SyntaxNode expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return _types.TryGetValue(expression, out AgniType? type) ? type : AgniType.Error;
    }

    public bool HasType(SyntaxNode expression)
    {
        ArgumentNullException.ThrowIfNull(expression);
        return _types.ContainsKey(expression);
    }

    public Symbol? SymbolOf(SyntaxNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return _symbols.TryGetValue(node, out Symbol? symbol) ? symbol : null;
    }
}
