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

    public IReadOnlyList<InterfaceSymbol> Interfaces { get; internal set; } = [];

    internal IReadOnlyDictionary<SyntaxNode, HashSet<GenericTypeRequirement>> GenericTypeRequirements { get; init; } =
        new Dictionary<SyntaxNode, HashSet<GenericTypeRequirement>>(ReferenceEqualityComparer.Instance);

    internal IReadOnlyCollection<(InterfaceSymbol Interface, AgniType Type)> ParallelProviders { get; init; } = [];

    internal IReadOnlyCollection<(TextSpan Span, AgniType Type)> ParallelInterfaceUses { get; init; } = [];

    internal IReadOnlyDictionary<FunctionSymbol, string> Effects { get; init; } = new Dictionary<FunctionSymbol, string>();

    internal IReadOnlyDictionary<FunctionSymbol, string> Visits { get; init; } = new Dictionary<FunctionSymbol, string>();

    internal bool? EvaluateRule(RangeTypeSymbol range, object value) =>
        new RuleEvaluator(_symbols, _types).Holds(range.Rule, range.Value, value);

    public IReadOnlyDictionary<SyntaxNode, DatabaseCall> DatabaseCalls { get; init; } = new Dictionary<SyntaxNode, DatabaseCall>(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<DatabaseCommandUse> DatabaseCommands { get; init; } = [];

    internal IReadOnlySet<FunctionSymbol> DatabaseUsers { get; init; } = new HashSet<FunctionSymbol>();

    public IReadOnlyDictionary<SyntaxNode, JsonCall> JsonCalls { get; init; } = new Dictionary<SyntaxNode, JsonCall>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, SettingsCall> SettingsCalls { get; init; } = new Dictionary<SyntaxNode, SettingsCall>(ReferenceEqualityComparer.Instance);

    public DatabaseSettings? DatabaseSettings { get; init; }

    public WebCallParts WebCalls { get; init; } = new();

    public IReadOnlyList<CheckedRoute> Routes { get; init; } = [];

    public ServeCall? Serve { get; init; }

    public IReadOnlyList<CheckedTableLine> TableLines { get; init; } = [];

    public IReadOnlyList<CheckedAccountsLine> AccountsLines { get; init; } = [];

    public CheckedRoute? AccountMessage { get; init; }

    public IReadOnlyList<UserRoleCheck> UserRoles { get; init; } = [];

    public IReadOnlyDictionary<SyntaxNode, string> RouteCommands { get; internal set; } = new Dictionary<SyntaxNode, string>(ReferenceEqualityComparer.Instance);

    public string? ModuleName { get; internal set; }

    internal PackageContractModule? PackageContract { get; set; }

    public int OwnershipLaps { get; internal init; }

    public SyntaxTree Tree { get; internal set; }

    public IReadOnlyList<FunctionSymbol> Functions { get; }

    public IReadOnlyList<TestSymbol> Tests { get; }

    public FunctionSymbol? Main { get; }

    public IReadOnlyList<(string ClrName, string AgniName)> ForeignTypeNames { get; init; } = [];

    public IReadOnlyList<ForeignBinding> Bindings { get; init; } = [];

    public IReadOnlyList<RangeTypeSymbol> RangeTypes { get; init; } = [];

    public IReadOnlyDictionary<SyntaxNode, RangeTypeSymbol> RangeChecks { get; init; } =
        new Dictionary<SyntaxNode, RangeTypeSymbol>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, RangeTypeSymbol> RangeCheckedAbove { get; init; } =
        new Dictionary<SyntaxNode, RangeTypeSymbol>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, RangeTypeSymbol> RangeConversions { get; init; } =
        new Dictionary<SyntaxNode, RangeTypeSymbol>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, AgniType> GenericComparisons { get; init; } =
        new Dictionary<SyntaxNode, AgniType>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, IReadOnlyList<AgniType>> TypeArguments { get; init; } =
        new Dictionary<SyntaxNode, IReadOnlyList<AgniType>>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, IReadOnlyList<Symbol>> Captures { get; init; } =
        new Dictionary<SyntaxNode, IReadOnlyList<Symbol>>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, IReadOnlyList<AgniType>> ParallelItemTypes { get; init; } =
        new Dictionary<SyntaxNode, IReadOnlyList<AgniType>>(ReferenceEqualityComparer.Instance);

    public IReadOnlyDictionary<SyntaxNode, IReadOnlyList<Symbol?>> LetPatternSymbols { get; init; } =
        new Dictionary<SyntaxNode, IReadOnlyList<Symbol?>>(ReferenceEqualityComparer.Instance);

    public IReadOnlySet<SyntaxNode> SnapshotLoops { get; init; } = new HashSet<SyntaxNode>(ReferenceEqualityComparer.Instance);

    public IReadOnlyList<Symbol> CapturesOf(SyntaxNode function)
    {
        ArgumentNullException.ThrowIfNull(function);
        return Captures.TryGetValue(function, out IReadOnlyList<Symbol>? found) ? found : [];
    }

    public IReadOnlyList<AgniType> TypeArgumentsOf(SyntaxNode call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return TypeArguments.TryGetValue(call, out IReadOnlyList<AgniType>? found) ? found : [];
    }

    public IReadOnlyList<Diagnostic> Diagnostics { get; internal set; }

    public bool HasErrors =>
        Diagnostics.Any(d => d.Severity == Severity.Error) || Tree.Diagnostics.Any(d => d.Severity == Severity.Error);

    public IEnumerable<Diagnostic> AllDiagnostics => Tree.Diagnostics.Concat(Diagnostics);

    public IReadOnlyList<AgniType> TypesInUse()
    {
        var seen = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        var found = new List<AgniType>();
        void Add(AgniType type)
        {
            if (type.IsError || !seen.Add(type))
            {
                return;
            }

            found.Add(type);
            if (type.Element is { } element)
            {
                Add(element);
            }

            if (type.Failure is { } failure)
            {
                Add(failure);
            }

            if (type.Base is { } plain)
            {
                Add(plain);
            }

            if (type.Key is { } key)
            {
                Add(key);
            }

            foreach (AgniType parameter in type.Parameters)
            {
                Add(parameter);
            }

            foreach (AgniType argument in type.Data?.Arguments ?? [])
            {
                Add(argument);
            }

            foreach (FieldSymbol field in type.Data?.Cases.SelectMany(c => c.Fields) ?? [])
            {
                Add(field.Type);
            }
        }

        foreach (AgniType example in GenericData.InterfaceExamples(DataTypes))
        {
            Add(example);
        }

        foreach (AgniType type in _types.Values)
        {
            Add(type);
        }

        foreach (Symbol symbol in _symbols.Values)
        {
            Add(symbol.Type);
        }

        foreach (FunctionSymbol function in Functions.Concat(DataTypes.SelectMany(d => d.Members).Select(m => m.Function))
            .Concat(Interfaces.SelectMany(i => i.Members)))
        {
            Add(function.ReturnType);
            foreach (ParameterSymbol parameter in function.Parameters)
            {
                Add(parameter.Type);
            }
        }

        foreach (DataTypeSymbol data in DataTypes)
        {
            Add(data.Type);
        }

        foreach (AgniType made in JsonTypes.MadeWhileReading(JsonCalls.Values, found))
        {
            Add(made);
        }

        foreach (AgniType used in Routes.Concat(AccountMessage is null ? [] : [AccountMessage]).SelectMany(static route => route.UsedTypes))
        {
            Add(used);
        }

        foreach (AgniType made in WebCalls.TypesInUse(found))
        {
            Add(made);
        }

        return found;
    }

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
