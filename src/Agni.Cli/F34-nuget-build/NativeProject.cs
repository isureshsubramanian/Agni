using System.Text;
using System.Xml.Linq;

namespace Agni.Cli;

internal sealed record NativeSettings(string Program, string Moniker, string System, bool Cultures, IReadOnlyList<string> References)
{
    public string NativeFolder => $"bin/Release/{Moniker}/{System}/native";

    public bool Windows => System.StartsWith("win-", StringComparison.Ordinal);

    public bool Mac => System.StartsWith("osx-", StringComparison.Ordinal);
}

internal static class NativeProject
{
    public const string FileName = "native.csproj";

    public const string InputFolder = "in";

    public const string PackageSource = "https://api.nuget.org/v3/index.json";

    private static readonly UTF8Encoding Utf8NoMark = new(false, true);

    public static string Text(NativeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var references = new XElement("ItemGroup");
        foreach (string file in settings.References)
        {
            references.Add(new XElement("Reference", new XAttribute("Include", Escape(Path.GetFileNameWithoutExtension(file))),
                new XElement("HintPath", InputFolder + "/" + Escape(file))));
        }

        references.Add(new XElement("KnownFrameworkReference", new XAttribute("Update", "Microsoft.NETCore.App"),
            new XAttribute("RuntimePackNamePatterns", "Microsoft.NETCore.App.Runtime.NativeAOT.**RID**")));
        var document = new XElement("Project",
            new XElement("PropertyGroup",
                Property("ImportDirectoryBuildProps", "false"),
                Property("ImportDirectoryBuildTargets", "false"),
                Property("ImportDirectoryPackagesProps", "false"),
                Property("ImportUserLocationsByWildcardBeforeMicrosoftCommonProps", "false"),
                Property("ImportUserLocationsByWildcardAfterMicrosoftCommonProps", "false"),
                Property("ImportUserLocationsByWildcardBeforeMicrosoftCommonTargets", "false"),
                Property("ImportUserLocationsByWildcardAfterMicrosoftCommonTargets", "false"),
                Property("ImportUserLocationsByWildcardBeforeMicrosoftCSharpTargets", "false"),
                Property("ImportUserLocationsByWildcardAfterMicrosoftCSharpTargets", "false")),
            new XElement("Import", new XAttribute("Project", "Sdk.props"), new XAttribute("Sdk", "Microsoft.NET.Sdk")),
            new XElement("PropertyGroup",
                Property("OutputType", "Exe"),
                Property("TargetFramework", settings.Moniker),
                Property("RuntimeIdentifier", settings.System),
                Property("AssemblyName", Escape(settings.Program)),
                Property("RootNamespace", "Program"),
                Property("Deterministic", "true"),
                Property("EnableDefaultItems", "false"),
                Property("GenerateAssemblyInfo", "false"),
                Property("GenerateTargetFrameworkAttribute", "false"),
                Property("ProduceReferenceAssembly", "false"),
                Property("UseAppHost", "false"),
                Property("DebugType", "none"),
                Property("DebugSymbols", "false"),
                Property("StripSymbols", "false"),
                Property("SatelliteResourceLanguages", "en"),
                Property("PublishAot", "true"),
                Property("NativeOutputPath", settings.NativeFolder + "/"),
                Property("PublishDir", "$(NativeOutputPath)"),
                Property("PublishTrimmed", "true"),
                Property("OptimizationPreference", "Speed"),
                Property("InvariantGlobalization", settings.Cultures ? "false" : "true"),
                Property("EnableTrimAnalyzer", "false"),
                Property("EnableAotAnalyzer", "false"),
                Property("EnableSingleFileAnalyzer", "false"),
                Property("TrimmerSingleWarn", "false"),
                Property("SuppressTrimAnalysisWarnings", "false"),
                Property("DisableTransitiveFrameworkReferenceDownloads", "true"),
                Property("ManagePackageVersionsCentrally", "false"),
                Property("NuGetAudit", "false"),
                Property("RestoreConfigFile", "$(MSBuildProjectDirectory)/nuget.config"),
                Property("RestorePackagesWithLockFile", "false"),
                settings.Windows ? Property("ControlFlowGuard", "Guard") : null),
            references,
            new XElement("Import", new XAttribute("Project", "Sdk.targets"), new XAttribute("Sdk", "Microsoft.NET.Sdk")),
            new XElement("Target", new XAttribute("Name", "CoreCompile"),
                new XElement("Copy", new XAttribute("SourceFiles", InputFolder + "/" + Escape(settings.Program) + ".dll"),
                    new XAttribute("DestinationFiles", "@(IntermediateAssembly)"))),
            new XElement("Target", new XAttribute("Name", "LinkSettings"), new XAttribute("BeforeTargets", "LinkNative"),
                new XElement("ItemGroup", LinkerArguments(settings).Select(static argument => new XElement("LinkerArg", new XAttribute("Include", argument))))));
        return document.ToString().ReplaceLineEndings("\n") + "\n";
    }

    public static IReadOnlyDictionary<string, string> Files(NativeSettings settings, string sdkVersion) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FileName] = Text(settings),
        ["Directory.Build.props"] = "<Project />\n",
        ["Directory.Build.targets"] = "<Project />\n",
        ["Directory.Packages.props"] = "<Project />\n",
        ["Directory.Build.rsp"] = string.Empty,
        [".editorconfig"] = "root = true\n",
        ["global.json"] = "{ \"sdk\": { \"version\": \"" + sdkVersion + "\", \"rollForward\": \"disable\", \"allowPrerelease\": false } }\n",
        ["nuget.config"] = new XElement("configuration",
            new XElement("packageSources", new XElement("clear"),
                new XElement("add", new XAttribute("key", "nuget.org"), new XAttribute("value", PackageSource))),
            new XElement("fallbackPackageFolders", new XElement("clear")),
            new XElement("disabledPackageSources", new XElement("clear"))).ToString().ReplaceLineEndings("\n") + "\n",
    };

    public static async Task WriteAsync(string folder, NativeSettings settings, string sdkVersion, CancellationToken cancellationToken)
    {
        foreach ((string name, string text) in Files(settings, sdkVersion))
        {
            await File.WriteAllTextAsync(Path.Combine(folder, name), text, Utf8NoMark, cancellationToken).ConfigureAwait(false);
        }
    }

    private static string[] LinkerArguments(NativeSettings settings) =>
        settings.Windows ? ["/Brepro", "/PDBALTPATH:%25_PDB%25", "/DEPENDENTLOADFLAG:0x800"]
        : settings.Mac ? ["-Wl,-reproducible", "-Wl,-S", "-Wl,-x"]
        : ["-Wl,-s"];

    private static XElement Property(string name, string value) => new(name, value);

    internal static string Escape(string text)
    {
        var escaped = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            escaped.Append(c is '%' or '*' or '?' or '@' or '$' or '(' or ')' or ';' or '\'' ? "%" + ((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture) : c.ToString());
        }

        return escaped.ToString();
    }
}
