using Agni.Syntax;

namespace Agni.Semantics;

internal sealed class PackagePrints
{
    private readonly Dictionary<SyntaxNode, string> _printing = new(ReferenceEqualityComparer.Instance);

    internal PackagePrints(IReadOnlyList<CheckedFile> packages)
    {
        PackageContractModule[] modules = [.. packages.Select(static file => file.PackageContract).OfType<PackageContractModule>()];
        foreach (CheckedFile file in packages)
        {
            if (file.PackageContract is not { } package)
            {
                continue;
            }

            IEnumerable<(FunctionSymbol Function, string Name)> functions = file.Functions.Select(static function => (function, function.Name))
                .Concat(file.DataTypes.SelectMany(static data => data.Members).Select(static member => (member.Function, member.QualifiedName)))
                .Concat(file.Interfaces.SelectMany(static iface => iface.Members.Select(member => (member, iface.Name + "." + member.Name))));
            foreach ((FunctionSymbol function, string name) in functions)
            {
                if (function.Declaration is { } declaration && modules.Any(module => module.PrintsIn(package.Alias, name)))
                {
                    _printing[declaration] = $"{name} of the package {package.Package}";
                }
            }
        }
    }

    internal string? Of(Symbol? symbol) => symbol is FunctionSymbol { Declaration: { } declaration } ? _printing.GetValueOrDefault(declaration) : null;
}
