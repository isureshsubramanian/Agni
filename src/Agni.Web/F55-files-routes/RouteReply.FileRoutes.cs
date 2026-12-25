using System.Buffers;

namespace Agni.Web;

internal sealed partial class RouteReply
{
    public override void ReplyRedirect(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!IsInside(address) || address.Any(static letter => letter is <= ' ' or >= (char)127))
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("A redirect must stay inside the site."));
        }

        Set(new WebAnswer(303, RedirectTo: address));
    }

    public override void ReplyRedirectOut(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (!Uri.TryCreate(address, UriKind.Absolute, out Uri? other) || other.Scheme != Uri.UriSchemeHttps || other.UserInfo.Length > 0
            || address.Any(static letter => letter is <= ' ' or >= (char)127))
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("A redirect to another site must be a plain https address."));
        }

        Set(new WebAnswer(303, At: other.AbsoluteUri));
    }

    public override void ReplyDownload(string file, string shownAs)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(shownAs);
        using (FileStream? found = FileRoutes.OpenKept(file))
        {
            if (found is null)
            {
                throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("The file to send is not in the files folder."));
            }
        }

        Set(new WebAnswer(200, Stream: (answer, token) => SendAsync(file, answer, token), Name: DownloadName(shownAs, file)));
    }

    internal static string DownloadName(string shownAs, string file)
    {
        string extension = file.EndsWith(".png", StringComparison.Ordinal) ? ".png" : ".jpg";
        string shown = UploadReading.ShownName(shownAs);
        if (shown.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            shown = shown[..^extension.Length];
        }

        return (shown.Length == 0 ? UploadReading.Unnamed : shown) + extension;
    }

    private static async Task SendAsync(string file, Stream answer, CancellationToken token)
    {
        FileStream content = FileRoutes.OpenKept(file) ?? throw new FileNotFoundException("The file to send left the files folder.");
        byte[] buffer = ArrayPool<byte>.Shared.Rent(FileSender.PartSize);
        try
        {
            await using (content.ConfigureAwait(false))
            {
                int count;
                while ((count = await content.ReadAsync(buffer.AsMemory(0, FileSender.PartSize), token).ConfigureAwait(false)) > 0)
                {
                    await answer.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
