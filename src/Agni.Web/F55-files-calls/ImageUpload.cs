namespace Agni.Web;

internal static class ImageUpload
{
    internal const int MaxProfileBytes = 65536;

    internal static async Task<string> RewriteAsync(Stream upload, Stream output, CancellationToken token)
    {
        var input = new PictureInput(upload);
        byte[] signature = new byte[2];
        await input.ReadAsync(signature, token).ConfigureAwait(false);
        switch (signature)
        {
            case [0x89, 0x50]:
                await PngUpload.RewriteAsync(input, output, token).ConfigureAwait(false);
                return ".png";
            case [0xff, 0xd8]:
                await output.WriteAsync(signature, token).ConfigureAwait(false);
                await JpegUpload.RewriteAsync(input, output, token).ConfigureAwait(false);
                return ".jpg";
            default:
                throw BadPicture();
        }
    }

    internal static void CheckDimensions(uint width, uint height)
    {
        if (width == 0 || height == 0 || (ulong)width * height > 50_000_000)
        {
            throw BadPicture();
        }
    }

    internal static UploadRefusedException BadPicture() => new(UploadFailure.BadPicture);
}
