namespace Agni.Semantics;

public sealed record PackageContractModule(
    string Package, string Version, string Alias, string Source, IReadOnlyDictionary<string, PackageContractFunction> Functions,
    IReadOnlyDictionary<string, PackageContractType> Types);

public sealed record PackageContractFunction(
    string Assembly, string Owner, IReadOnlyList<string> ProvedEnsures);

public sealed record PackageContractType(string Assembly, string Name);
