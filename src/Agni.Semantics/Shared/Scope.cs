namespace Agni.Semantics;

public enum ScopeKind
{
    File,

    Function,

    Block,
}

public sealed class Scope
{
    private readonly Dictionary<string, Symbol> _symbols = new(StringComparer.Ordinal);

    public Scope(ScopeKind kind, Scope? parent)
    {
        if (kind == ScopeKind.File && parent is not null)
        {
            throw new ArgumentException("The file scope is the outermost scope.", nameof(parent));
        }

        if (kind != ScopeKind.File && parent is null)
        {
            throw new ArgumentNullException(nameof(parent), "Only the file scope has no parent.");
        }

        Kind = kind;
        Parent = parent;
    }

    internal ModuleScope? Modules { get; set; }

    public ScopeKind Kind { get; }

    public Scope? Parent { get; }

    public IEnumerable<Symbol> Symbols => _symbols.Values;

    public bool HasLostName { get; set; }

    public bool LostNameVisible()
    {
        for (Scope? scope = this; scope is not null && scope.Kind != ScopeKind.File; scope = scope.Parent)
        {
            if (scope.HasLostName)
            {
                return true;
            }
        }

        return false;
    }

    public bool TryDeclare(Symbol symbol)
    {
        ArgumentNullException.ThrowIfNull(symbol);
        return _symbols.TryAdd(symbol.Name, symbol);
    }

    public Symbol? Lookup(string name)
    {
        for (Scope? scope = this; scope is not null; scope = scope.Parent)
        {
            if (scope._symbols.TryGetValue(name, out Symbol? symbol))
            {
                return symbol;
            }
        }

        return null;
    }

    public Symbol? LookupInsideFunction(string name)
    {
        for (Scope? scope = this; scope is not null && scope.Kind != ScopeKind.File; scope = scope.Parent)
        {
            if (scope._symbols.TryGetValue(name, out Symbol? symbol))
            {
                return symbol;
            }
        }

        return null;
    }

    public IEnumerable<Symbol> VisibleSymbols()
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (Scope? scope = this; scope is not null; scope = scope.Parent)
        {
            foreach (Symbol symbol in scope._symbols.Values)
            {
                if (seen.Add(symbol.Name))
                {
                    yield return symbol;
                }
            }
        }
    }
}
