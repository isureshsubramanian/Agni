using System.Buffers.Binary;
using System.Text;

namespace Agni.Web;

internal static class PngUpload
{
    private static readonly byte[] s_signature = [0x89, .. "PNG\r\n\x1a\n"u8];

    internal static async Task RewriteAsync(PictureInput input, Stream output, CancellationToken token)
    {
        byte[] header = new byte[8];
        await input.ReadAsync(header.AsMemory(2), token).ConfigureAwait(false);
        if (!header.AsSpan(2).SequenceEqual(s_signature.AsSpan(2)))
        {
            throw ImageUpload.BadPicture();
        }

        await output.WriteAsync(s_signature, token).ConfigureAwait(false);
        PngHeader? picture = null;
        bool dataSeen = false;
        bool profileSeen = false;
        while (true)
        {
            await input.ReadAsync(header, token).ConfigureAwait(false);
            uint length = BinaryPrimitives.ReadUInt32BigEndian(header);
            string kind = Encoding.ASCII.GetString(header, 4, 4);
            if (length > input.Length || (picture is null) != (kind == "IHDR") || !kind.All(char.IsAsciiLetter))
            {
                throw ImageUpload.BadPicture();
            }

            long rest = (long)length + 4;
            if (picture is null)
            {
                picture = await CopyHeaderAsync(input, output, header, length, token).ConfigureAwait(false);
                continue;
            }

            switch (kind)
            {
                case "IDAT":
                    dataSeen = true;
                    await CopyChunkAsync(input, output, header, rest, token).ConfigureAwait(false);
                    break;
                case "IEND":
                    if (length != 0 || !dataSeen)
                    {
                        throw ImageUpload.BadPicture();
                    }

                    await CopyChunkAsync(input, output, header, rest, token).ConfigureAwait(false);
                    return;
                case "fcTL" or "fdAT" when picture.Animated:
                    if (kind == "fcTL" ? length != 26 : length < 4 || !dataSeen)
                    {
                        throw ImageUpload.BadPicture();
                    }

                    await CopyChunkAsync(input, output, header, rest, token).ConfigureAwait(false);
                    break;
                case "iCCP" when !profileSeen && !dataSeen && length <= ImageUpload.MaxProfileBytes + 81:
                    profileSeen = true;
                    await CopyProfileAsync(input, output, header, (int)length, token).ConfigureAwait(false);
                    break;
                case "acTL" when dataSeen:
                case "iCCP" or "fcTL" or "fdAT":
                    await input.CopyAsync(null, rest, token).ConfigureAwait(false);
                    break;
                case "PLTE" or "tRNS" or "gAMA" or "cHRM" or "sRGB" or "sBIT" or "bKGD" or "pHYs" or "acTL":
                    if (!picture.Accepts(kind, (int)Math.Min(length, int.MaxValue)))
                    {
                        throw ImageUpload.BadPicture();
                    }

                    await CopyChunkAsync(input, output, header, rest, token).ConfigureAwait(false);
                    break;
                default:
                    if (char.IsAsciiLetterUpper(kind[0]))
                    {
                        throw ImageUpload.BadPicture();
                    }

                    await input.CopyAsync(null, rest, token).ConfigureAwait(false);
                    break;
            }
        }
    }

    private static async Task<PngHeader> CopyHeaderAsync(PictureInput input, Stream output, byte[] header, uint length, CancellationToken token)
    {
        if (length != 13)
        {
            throw ImageUpload.BadPicture();
        }

        byte[] payload = new byte[17];
        await input.ReadAsync(payload, token).ConfigureAwait(false);
        var picture = new PngHeader(payload);
        await output.WriteAsync(header, token).ConfigureAwait(false);
        await output.WriteAsync(payload, token).ConfigureAwait(false);
        return picture;
    }

    private static async Task CopyChunkAsync(PictureInput input, Stream output, byte[] header, long rest, CancellationToken token)
    {
        await output.WriteAsync(header, token).ConfigureAwait(false);
        await input.CopyAsync(output, rest, token).ConfigureAwait(false);
    }

    private static async Task CopyProfileAsync(PictureInput input, Stream output, byte[] header, int size, CancellationToken token)
    {
        byte[] payload = new byte[size + 4];
        await input.ReadAsync(payload, token).ConfigureAwait(false);
        int separator = Array.IndexOf(payload, (byte)0, 0, size);
        int profileSize = size - separator - 2;
        if (separator is < 1 or > 79 || profileSize is < 1 or > ImageUpload.MaxProfileBytes || payload[separator + 1] != 0)
        {
            return;
        }

        byte[] chunk = [.. header, .. "icc\0\0"u8, .. payload.AsSpan(separator + 2, profileSize), 0, 0, 0, 0];
        BinaryPrimitives.WriteInt32BigEndian(chunk, chunk.Length - 12);
        BinaryPrimitives.WriteUInt32BigEndian(chunk.AsSpan(chunk.Length - 4), PngChecksum.Of(chunk.AsSpan(4, chunk.Length - 8)));
        await output.WriteAsync(chunk, token).ConfigureAwait(false);
    }
}
