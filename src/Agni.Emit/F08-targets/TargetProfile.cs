namespace Agni.Emit;

public sealed class TargetProfile
{
    private readonly HashSet<string> _capabilities;

    public TargetProfile(string moniker, int major, IEnumerable<string> capabilities)
        : this(moniker, major, capabilities, isWeb: false, [])
    {
    }

    private TargetProfile(string moniker, int major, IEnumerable<string> capabilities, bool isWeb, IReadOnlyList<string> webCalls)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moniker);
        ArgumentNullException.ThrowIfNull(capabilities);
        Moniker = moniker;
        Major = major;
        IsWeb = isWeb;
        WebCalls = webCalls;
        _capabilities = new HashSet<string>(capabilities, StringComparer.Ordinal);
    }

    public string Moniker { get; }

    public int Major { get; }

    public bool IsWeb { get; }

    public const string WebFrameworkName = "Microsoft.AspNetCore.App";

    public IReadOnlyList<string> WebCalls { get; }

    public TargetProfile WithWeb() => IsWeb ? this : new TargetProfile(Moniker, Major, Capabilities, isWeb: true, WebCalls) { SiteFolder = SiteFolder, IsLibrary = IsLibrary };

    public TargetProfile WithWeb(IEnumerable<string> calls)
    {
        ArgumentNullException.ThrowIfNull(calls);
        return new TargetProfile(Moniker, Major, Capabilities, isWeb: true, [.. calls]) { SiteFolder = SiteFolder, IsLibrary = IsLibrary };
    }

    public string? SiteFolder { get; private init; }

    public TargetProfile WithSiteFolder(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        return new TargetProfile(Moniker, Major, Capabilities, IsWeb, WebCalls) { SiteFolder = Path.GetFullPath(folder), IsLibrary = IsLibrary };
    }

    public bool IsLibrary { get; private init; }

    public TargetProfile AsLibrary() => new(Moniker, Major, Capabilities, IsWeb, WebCalls) { SiteFolder = SiteFolder, IsLibrary = true };

    public string FrameworkName { get; } = "Microsoft.NETCore.App";

    public string FrameworkMinimumVersion => Major.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0.0";

    public string ReferenceSubfolder => Path.Combine("ref", Moniker);

    public IReadOnlyCollection<string> Capabilities => _capabilities;

    public bool Provides(string capability) => _capabilities.Contains(capability);

    public override string ToString() => Moniker;
}
