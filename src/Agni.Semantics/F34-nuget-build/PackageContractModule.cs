namespace Agni.Semantics;

public sealed record PackageContractModule(
    string Package, string Version, string Alias, string Source, IReadOnlyDictionary<string, PackageContractFunction> Functions,
    IReadOnlyDictionary<string, PackageContractType> Types)
{
    public const string ModulePrefix = "$package$";
}

public sealed record PackageContractFunction(
    string Assembly, string Owner, IReadOnlyList<string> ProvedEnsures, string ClrMember);

public sealed record PackageContractType(string Assembly, string Name)
{
    public IReadOnlySet<string> PrivateFunctions { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}
