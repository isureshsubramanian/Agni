namespace Agni.Emit;

public sealed class TargetProfile
{
    private readonly HashSet<string> _capabilities;

    public TargetProfile(string moniker, int major, IEnumerable<string> capabilities)
        : this(moniker, major, capabilities, isWeb: false)
    {
    }

    private TargetProfile(string moniker, int major, IEnumerable<string> capabilities, bool isWeb)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(moniker);
        ArgumentNullException.ThrowIfNull(capabilities);
        Moniker = moniker;
        Major = major;
        IsWeb = isWeb;
        _capabilities = new HashSet<string>(capabilities, StringComparer.Ordinal);
    }

    public string Moniker { get; }

    public int Major { get; }

    public bool IsWeb { get; }

    public const string WebFrameworkName = "Microsoft.AspNetCore.App";

    public TargetProfile WithWeb() => IsWeb ? this : new TargetProfile(Moniker, Major, Capabilities, isWeb: true);

    public string FrameworkName { get; } = "Microsoft.NETCore.App";

    public string FrameworkMinimumVersion => Major.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".0.0";

    public string ReferenceSubfolder => Path.Combine("ref", Moniker);

    public IReadOnlyCollection<string> Capabilities => _capabilities;

    public bool Provides(string capability) => _capabilities.Contains(capability);

    public override string ToString() => Moniker;
}
