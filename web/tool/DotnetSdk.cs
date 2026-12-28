using System.Runtime.InteropServices;
using System.Xml;
using System.Xml.Linq;

namespace AgniWeb.Tool;

internal sealed record DotnetSdk(string Root, string Version, string Runtime)
{
    public const string Moniker = "net11.0";

    private const int Major = 11;
    private const string Install = "Install the newest .NET 11 SDK from https://dotnet.microsoft.com/download and run agniweb build again.";

    private static readonly Version Oldest = new(11, 0, 1);

    public string Dotnet => Path.Combine(Root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");

    public static string RunningRoot() =>
        Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));

    public static DotnetSdk Find(string root)
    {
        string folder = Path.Combine(root, "sdk");
        string? sdk = Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Select(static path => Path.GetFileName(path)).Where(static name => Number(name)?.Major == Major).MaxBy(Number)
            : null;
        if (sdk is null)
        {
            throw new NotBuiltException($"No .NET 11 SDK was found in {root}. {Install}");
        }

        (string? compiler, string? web) = Bundled(Path.Combine(folder, sdk, "Microsoft.NETCoreSdk.BundledVersions.props"));
        if (Number(compiler) is not { } compilerNumber || Number(web) is not { } webNumber)
        {
            throw new NotBuiltException($"The .NET SDK {sdk} cannot make native programs. {Install}");
        }

        if (compilerNumber < Oldest || webNumber < Oldest)
        {
            throw new NotBuiltException($"The .NET SDK {sdk} would put .NET {(compilerNumber < webNumber ? compiler : web)} into the website, and that version has known security holes. {Install}");
        }

        return compiler == web ? new DotnetSdk(root, sdk, compiler!) : throw new NotBuiltException($"The .NET SDK {sdk} holds two different .NET versions. {Install}");
    }

    public string? UsedProblem(IEnumerable<string> compilerInput)
    {
        Dictionary<string, HashSet<string>> used = new(StringComparer.Ordinal) { ["microsoft.netcore.app.runtime."] = [], ["microsoft.aspnetcore.app.runtime."] = [] };
        foreach (string line in compilerInput)
        {
            string[] parts = line.Split('/', '\\');
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                foreach ((string start, HashSet<string> versions) in used)
                {
                    if (parts[i].StartsWith(start, StringComparison.OrdinalIgnoreCase))
                    {
                        versions.Add(parts[i + 1]);
                    }
                }
            }
        }

        return used.Values.All(versions => versions.SetEquals([Runtime]))
            ? null
            : $"The front program does not hold .NET {Runtime} alone, so it was not made.";
    }

    private static (string? Compiler, string? Web) Bundled(string path)
    {
        try
        {
            XDocument versions = XDocument.Load(path);
            XElement? compiler = versions.Descendants("KnownILCompilerPack").FirstOrDefault(static item => (string?)item.Attribute("TargetFramework") == Moniker);
            XElement? web = versions.Descendants("KnownFrameworkReference")
                .FirstOrDefault(static item => (string?)item.Attribute("Include") == "Microsoft.AspNetCore.App" && (string?)item.Attribute("TargetFramework") == Moniker);
            return ((string?)compiler?.Attribute("ILCompilerPackVersion"), (string?)web?.Attribute("LatestRuntimeFrameworkVersion"));
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException or XmlException)
        {
            return (null, null);
        }
    }

    private static Version? Number(string? text) => System.Version.TryParse(text, out Version? version) && version.Build >= 0 ? version : null;
}
