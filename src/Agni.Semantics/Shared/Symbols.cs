using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public enum SymbolKind
{
    Function,

    Parameter,

    LetValue,

    VarVariable,

    LoopValue,

    Test,

    DataType,

    Case,

    Field,

    Interface,
}

public enum ParameterMarker
{
    None,

    Mut,

    Owned,
}

public abstract class Symbol
{
    private protected Symbol(string name, SymbolKind kind, AgniType type, SyntaxNode? declaration, TextSpan nameSpan)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(type);
        Name = name;
        Kind = kind;
        Type = type;
        Declaration = declaration;
        NameSpan = nameSpan;
    }

    public string Name { get; }

    public SymbolKind Kind { get; }

    public AgniType Type { get; }

    public SyntaxNode? Declaration { get; }

    public TextSpan NameSpan { get; }

    public bool IsAssignable => Kind == SymbolKind.VarVariable || this is ParameterSymbol { Marker: not ParameterMarker.None };

    public override string ToString() => $"{Kind} {Name}: {Type}";
}

public sealed record FunctionSignature(IReadOnlyList<AgniType> ParameterTypes, AgniType ReturnType)
{
    public override string ToString() => $"({string.Join(", ", ParameterTypes)}) -> {ReturnType}";
}

public sealed class ParameterSymbol : Symbol
{
    public ParameterSymbol(string name, AgniType type, ParameterMarker marker, SyntaxNode? declaration, TextSpan nameSpan)
        : base(name, SymbolKind.Parameter, type, declaration, nameSpan)
    {
        Marker = marker;
    }

    public ParameterMarker Marker { get; }
}

public sealed class LocalSymbol : Symbol
{
    public LocalSymbol(string name, SymbolKind kind, AgniType type, SyntaxNode declaration, TextSpan nameSpan)
        : base(name, CheckKind(kind), type, declaration, nameSpan)
    {
    }

    private static SymbolKind CheckKind(SymbolKind kind) =>
        kind is SymbolKind.LetValue or SymbolKind.VarVariable or SymbolKind.LoopValue
            ? kind
            : throw new ArgumentOutOfRangeException(nameof(kind), "A local is a let value, a var variable or a loop value.");
}

public sealed class FunctionSymbol : Symbol
{
    public FunctionSymbol(
        string name,
        IReadOnlyList<ParameterSymbol> parameters,
        AgniType returnType,
        bool isPublic,
        SyntaxNode? declaration,
        TextSpan nameSpan,
        bool isBuiltIn = false)
        : base(name, SymbolKind.Function, returnType, declaration, nameSpan)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        Parameters = [.. parameters];
        IsPublic = isPublic;
        IsBuiltIn = isBuiltIn;
        Signature = new FunctionSignature([.. Parameters.Select(p => p.Type)], returnType);
    }

    public IReadOnlyList<ParameterSymbol> Parameters { get; }

    public AgniType ReturnType => Type;

    public bool IsPublic { get; }

    public bool IsBuiltIn { get; }

    public FunctionSignature Signature { get; }

    public ForeignBinding? Foreign { get; init; }

    public bool ChangesOwner { get; init; }

    public bool IsAsync { get; init; }

    public bool AsyncHeaderRejected { get; init; }

    public IReadOnlyList<AgniType> TypeParameters { get; init; } = [];

    public bool IsGeneric => TypeParameters.Count > 0;

    public CollectionOperation Collection { get; init; }

    public InterfaceSymbol? InterfaceOwner { get; init; }

    public IReadOnlyList<InheritedPromise> InheritedPromises { get; internal set; } = [];

    public Symbol? ValueOf { get; init; }
}

public sealed class TestSymbol : Symbol
{
    public TestSymbol(string title, SyntaxNode declaration, TextSpan nameSpan)
        : base(title, SymbolKind.Test, AgniType.Nothing, declaration, nameSpan)
    {
    }
}

public sealed class InterfaceSymbol : Symbol
{
    internal InterfaceSymbol(string name, bool isPublic, SyntaxNode declaration, TextSpan nameSpan)
        : base(name, SymbolKind.Interface, AgniType.ForInterface(name), declaration, nameSpan)
    {
        IsPublic = isPublic;
        Type.Attach(this);
    }

    public bool IsPublic { get; }

    public IReadOnlyList<FunctionSymbol> Members { get; internal set; } = [];

    public FunctionSymbol? FindMember(string name) =>
        Members.FirstOrDefault(member => string.Equals(member.Name, name, StringComparison.Ordinal));
}
