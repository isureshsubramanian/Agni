using System.Collections.Immutable;
using System.Reflection.Metadata;

namespace Agni.Emit;

public sealed class LibraryIdentity : IEquatable<LibraryIdentity>
{
    public LibraryIdentity(string name, Version version, string culture, ImmutableArray<byte> publicKeyToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(version);
        Name = name;
        Version = version;
        Culture = culture ?? string.Empty;
        PublicKeyToken = publicKeyToken.IsDefault ? [] : publicKeyToken;
    }

    public string Name { get; }

    public Version Version { get; }

    public string Culture { get; }

    public ImmutableArray<byte> PublicKeyToken { get; }

    public string PublicKeyTokenText => Convert.ToHexStringLower(PublicKeyToken.AsSpan());

    internal static LibraryIdentity Read(MetadataReader reader)
    {
        AssemblyDefinition definition = reader.GetAssemblyDefinition();
        byte[]? token = definition.GetAssemblyName().GetPublicKeyToken();
        return new LibraryIdentity(
            reader.GetString(definition.Name),
            definition.Version,
            reader.GetString(definition.Culture),
            token is null ? [] : [.. token]);
    }

    public bool Equals(LibraryIdentity? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && Version == other.Version;

    public override bool Equals(object? obj) => Equals(obj as LibraryIdentity);

    public override int GetHashCode() => HashCode.Combine(StringComparer.Ordinal.GetHashCode(Name), Version);

    public override string ToString() =>
        Name + ", Version=" + Version + ", PublicKeyToken=" + (PublicKeyToken.IsEmpty ? "null" : PublicKeyTokenText);
}
