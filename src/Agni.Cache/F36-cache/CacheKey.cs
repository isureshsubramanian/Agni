using System.Security.Cryptography;
using Agni.Kernel;

namespace Agni.Cache;

public sealed record CacheKey
{
    private const int FormatVersion = 1;

    private static readonly Lazy<byte[]> KernelSha256 = new(HashKernel);

    private CacheKey(string hex)
    {
        Hex = hex;
    }

    public string Hex { get; }

    public static CacheKey Of(string goal, IReadOnlyList<string> assumptions) =>
        Of(goal, assumptions, FormatVersion, ProofKernel.Header);

    public static CacheKey Of(string goal, IReadOnlyList<string> assumptions, string? profile) =>
        Of(goal, assumptions, FormatVersion, ProofKernel.Header, profile);

    internal static CacheKey Of(string goal, IReadOnlyList<string> assumptions, int formatVersion, string kernelVersion) =>
        Of(goal, assumptions, formatVersion, kernelVersion, null);

    internal static CacheKey Of(string goal, IReadOnlyList<string> assumptions, int formatVersion, string kernelVersion, string? profile)
    {
        ArgumentNullException.ThrowIfNull(goal);
        ArgumentNullException.ThrowIfNull(assumptions);
        using var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write(formatVersion);
        WriteText(writer, kernelVersion);
        byte[] kernel = KernelSha256.Value;
        writer.Write(kernel.Length);
        writer.Write(kernel);
        WriteText(writer, goal);
        writer.Write(assumptions.Count);
        foreach (string assumption in assumptions)
        {
            ArgumentNullException.ThrowIfNull(assumption, nameof(assumptions));
            WriteText(writer, assumption);
        }

        if (profile is not null)
        {
            WriteText(writer, profile);
        }

        bytes.Position = 0;
        return new CacheKey(Convert.ToHexStringLower(SHA256.HashData(bytes)));
    }

    public override string ToString() => Hex;

    private static void WriteText(BinaryWriter writer, string text)
    {
        writer.Write(text.Length);
        foreach (char unit in text)
        {
            writer.Write((ushort)unit);
        }
    }

    private static byte[] HashKernel()
    {
        string path = typeof(ProofKernel).Assembly.Location;
        if (path.Length == 0)
        {
            throw new IOException("The proof kernel has no assembly file.");
        }

        using FileStream stream = File.OpenRead(path);
        return SHA256.HashData(stream);
    }
}
