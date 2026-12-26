namespace Agni.Semantics;

public sealed record PackageContractModule(
    string Package, string Version, string Alias, string Source, IReadOnlyDictionary<string, PackageContractFunction> Functions,
    IReadOnlyDictionary<string, PackageContractType> Types)
{
    public const string ModuleMark = "$package$";

    public IReadOnlyDictionary<string, string> Imports { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    public IReadOnlySet<string> PublicTypes { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> InterfaceMembers { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public IReadOnlyList<string> ExternalInterfaces { get; init; } = [];

    public IReadOnlyList<PackageInterfaceProvider> Providers { get; init; } = [];

    public IReadOnlyDictionary<string, FunctionLabels> InterfaceLabels { get; init; } =
        new Dictionary<string, FunctionLabels>(StringComparer.Ordinal);

    public IReadOnlySet<string> Prints { get; init; } = new HashSet<string>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlyList<string>> InterfaceEnsures { get; init; } =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, IReadOnlySet<string>> AssumableInterfaceEnsures { get; init; } =
        new Dictionary<string, IReadOnlySet<string>>(StringComparer.Ordinal);

    public bool PrintsIn(string alias, string member) =>
        Prints.Contains(string.Equals(alias, Alias, StringComparison.Ordinal) ? member : alias + "." + member);

    public static string ModuleName(string alias) => ModuleMark + alias;

    public static string WithoutMark(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.StartsWith(ModuleMark, StringComparison.Ordinal) ? name[ModuleMark.Length..] : name;
    }
}

public sealed record PackageContractFunction(
    string Assembly, string Owner, IReadOnlyList<string> ProvedEnsures, string ClrMember)
{
    public bool ThroughInterface { get; init; }

    public FunctionLabels? Labels { get; init; }
}

public sealed record PackageContractType(string Assembly, string Name)
{
    public IReadOnlySet<string> PrivateFunctions { get; init; } = new HashSet<string>(StringComparer.Ordinal);
}

public sealed record PackageInterfaceProvider(string Interface, string Member, IReadOnlySet<string> Proved);
