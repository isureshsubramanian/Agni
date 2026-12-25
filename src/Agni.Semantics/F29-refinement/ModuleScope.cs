using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class ModuleScope(Dictionary<string, CheckedFile?> imports, Dictionary<SyntaxNode, CheckedFile> declarations, SyntaxNode? refines, Dictionary<string, CaseSymbol> builtInRecords)
{
    public SyntaxNode? Refines { get; } = refines;

    public Dictionary<string, CaseSymbol> BuiltInRecords { get; } = builtInRecords;

    public bool Contains(string name) => imports.ContainsKey(name);

    public bool TryGet(string name, out CheckedFile? file) => imports.TryGetValue(name, out file);

    public IEnumerable<CheckedFile> Imported => imports.Values.OfType<CheckedFile>();

    public SourceFile SourceOf(Symbol symbol, SourceFile fallback) =>
        FileOf(symbol)?.Tree.File ?? fallback;

    public CheckedFile? FileOf(Symbol symbol) =>
        symbol.Declaration is { } declaration ? declarations.GetValueOrDefault(declaration) : null;

    public string? ModuleNameOf(Symbol symbol, SyntaxTree currentTree)
    {
        if (FileOf(symbol) is not { } owner || ReferenceEquals(owner.Tree, currentTree))
        {
            return null;
        }

        if (owner.PackageContract is { } package)
        {
            return package.Alias;
        }

        foreach (var (name, imported) in imports)
        {
            if (ReferenceEquals(imported, owner))
            {
                return name;
            }
        }

        if (!string.IsNullOrEmpty(owner.ModuleName))
        {
            return PackageContractModule.WithoutMark(owner.ModuleName);
        }

        string stem = Path.GetFileNameWithoutExtension(owner.Tree.File.Path);
        return stem.Length > 0 ? stem : null;
    }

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
