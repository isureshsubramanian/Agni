using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class ModuleScope(Dictionary<string, CheckedFile?> imports, Dictionary<SyntaxNode, CheckedFile> declarations, SyntaxNode? refines)
{
    public SyntaxNode? Refines { get; } = refines;

    public bool Contains(string name) => imports.ContainsKey(name);

    public bool TryGet(string name, out CheckedFile? file) => imports.TryGetValue(name, out file);

    public SourceFile SourceOf(Symbol symbol, SourceFile fallback) =>
        FileOf(symbol)?.Tree.File ?? fallback;

    public CheckedFile? FileOf(Symbol symbol) =>
        symbol.Declaration is { } declaration ? declarations.GetValueOrDefault(declaration) : null;

    public static bool IsPublic(Symbol symbol) => symbol switch
    {
        FunctionSymbol function => function.IsPublic,
        DataTypeSymbol data => data.IsPublic,
        CaseSymbol made => made.Owner.IsPublic,
        InterfaceSymbol iface => iface.IsPublic,
        RangeTypeSymbol range => range.IsPublic,
        _ => false,
    };
}
