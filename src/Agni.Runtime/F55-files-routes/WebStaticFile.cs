namespace Agni.Runtime;

public sealed record WebStaticFile(string Address, string RelativePath, long Length, string ContentType, string Hash, string Parts)
{
    public const int PartSize = 65_536;
}
