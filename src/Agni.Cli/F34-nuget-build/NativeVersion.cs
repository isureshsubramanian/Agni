using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Agni.Runtime;

namespace Agni.Cli;

internal sealed record NativeVersion(string Sdk, string Runtime)
{
    private static readonly string[] Packs = ["microsoft.dotnet.ilcompiler", "runtime.{0}.microsoft.dotnet.ilcompiler", "microsoft.netcore.app.runtime.nativeaot.{0}"];

    public static (NativeVersion? Found, string? Problem) Read(string root, string moniker, string system)
    {
        string? sdk = Installed(root);
        if (sdk is null)
        {
            return (null, $"The .NET {JsonVersion.Major} SDK was not found in '{Shown(root)}'. Agni needs it to make a program. Install it from https://dotnet.microsoft.com/download and run agni build again.");
        }

        string path = Path.Combine(root, "sdk", sdk, "Microsoft.NETCoreSdk.BundledVersions.props");
        try
        {
            XElement? pack = XDocument.Load(path).Descendants("KnownILCompilerPack")
                .FirstOrDefault(item => (string?)item.Attribute("TargetFramework") == moniker);
            string? version = (string?)pack?.Attribute("ILCompilerPackVersion");
            string[] systems = ((string?)pack?.Attribute("ILCompilerRuntimeIdentifiers") ?? string.Empty).Split(';');
            if (version is null || Parsed(version) is null)
            {
                return (null, $"The .NET SDK {sdk} cannot make native programs for {moniker}. Install the newest .NET {JsonVersion.Major} SDK and run agni build again.");
            }

            return !systems.Contains(system, StringComparer.Ordinal)
                ? (null, $"The .NET SDK {sdk} cannot make native programs on this system ({system}).")
                : TooOld(version) is { } old ? (null, old) : (new NativeVersion(sdk, version), null);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or XmlException)
        {
            return (null, $"The .NET SDK {sdk} could not be read: {exception.Message}");
        }
    }

    public static string? TooOld(string version) =>
        Parsed(version) is { } found && found >= new Version(JsonVersion.Oldest)
            ? null
            : $"The installed .NET SDK would put .NET {version} into the program, and that version has known security holes. Agni needs .NET {JsonVersion.Oldest} or later. Install the newest .NET {JsonVersion.Major} SDK from https://dotnet.microsoft.com/download and run agni build again.";

    public bool IsDownloaded(string packages, string system) =>
        Packs.All(pack => File.Exists(Path.Combine(packages, string.Format(CultureInfo.InvariantCulture, pack, system), Runtime, ".nupkg.metadata")));

    public string? UsedProblem(IEnumerable<string> compilerInput)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        foreach (string line in compilerInput)
        {
            string[] parts = line.Split('/', '\\');
            for (int i = 0; i + 1 < parts.Length; i++)
            {
                if (parts[i].StartsWith("microsoft.netcore.app.runtime.", StringComparison.OrdinalIgnoreCase)
                    || parts[i].EndsWith("microsoft.dotnet.ilcompiler", StringComparison.OrdinalIgnoreCase))
                {
                    used.Add(parts[i + 1]);
                }
            }
        }

        if (used.Count == 0)
        {
            return "Agni could not see which .NET version went into the program, so it was not made.";
        }

        return used.Select(TooOld).FirstOrDefault(static problem => problem is not null)
            ?? (used.SetEquals([Runtime]) ? null
                : $"The program would hold .NET {string.Join(" and ", used.Order(StringComparer.Ordinal))}, but Agni asked for {Runtime}, so it was not made.");
    }

    private static string? Installed(string root)
    {
        string folder = Path.Combine(root, "sdk");
        return Directory.Exists(folder)
            ? Directory.EnumerateDirectories(folder).Select(static path => Path.GetFileName(path)!)
                .Where(static name => Parsed(name) is { } version && version.Major == JsonVersion.Major)
                .MaxBy(static name => Parsed(name))
            : null;
    }

    private static Version? Parsed(string text) => Version.TryParse(text, out Version? version) && version.Build >= 0 ? version : null;

    private static string Shown(string path) => path.Replace('\\', '/');
}
