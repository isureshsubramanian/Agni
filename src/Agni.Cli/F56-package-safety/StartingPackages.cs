using System.Text.Json;

namespace Agni.Cli;

internal sealed class StartingPackages(StartingPackageFile file)
{
    private const string ResourceName = "starting-packages.json";

    private static readonly Lazy<StartingPackages> Delivered = new(Load);

    private readonly Dictionary<string, StartingPackage> _packages =
        file.Packages.ToDictionary(static package => PackageLock.Key(package.Name, package.Version), StringComparer.Ordinal);

    public static StartingPackages Default => Delivered.Value;

    public IReadOnlyList<StartingDriver> Drivers => file.Drivers;

    public StartingPackage? Find(string name, string version) => _packages.GetValueOrDefault(PackageLock.Key(name, version));

    public string? DriverVersion(string name) => file.Drivers.FirstOrDefault(driver =>
        string.Equals(driver.Name, name, StringComparison.OrdinalIgnoreCase))?.Version;

    public bool ListsDriver(string name, string? version) => file.Drivers.Any(driver =>
        string.Equals(driver.Name, name, StringComparison.OrdinalIgnoreCase) && string.Equals(driver.Version, version, StringComparison.OrdinalIgnoreCase));

    private static StartingPackages Load()
    {
        using Stream stream = typeof(StartingPackages).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidDataException("Agni's starting list of packages is missing.");
        return new StartingPackages(JsonSerializer.Deserialize<StartingPackageFile>(stream, PackageJson.Format)
            ?? throw new InvalidDataException("Agni's starting list of packages is empty."));
    }
}
