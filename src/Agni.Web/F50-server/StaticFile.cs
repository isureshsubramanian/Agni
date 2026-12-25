namespace Agni.Web;

public sealed record StaticFile(string Address, string FilePath, string ContentType)
{
    public long? Length { get; init; }

    public string? Hash { get; init; }

    public string Parts { get; init; } = string.Empty;

    public AccessRule? Access { get; init; }

    public string? Folder { get; init; }
}
