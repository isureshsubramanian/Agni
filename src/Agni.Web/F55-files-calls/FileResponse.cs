using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.StaticFiles;

namespace Agni.Web;

internal sealed class FileResponse(Func<Stream?> open, string name, string? displayName = null) : IResult
{
    private static readonly FileExtensionContentTypeProvider s_types = new();

    internal static string ContentType(string name) =>
        s_types.TryGetContentType(name, out string? type) ? type : "application/octet-stream";

    public async Task ExecuteAsync(HttpContext context)
    {
        if (!HttpMethods.IsGet(context.Request.Method) && !HttpMethods.IsHead(context.Request.Method))
        {
            context.Response.Headers.Allow = "GET, HEAD";
            context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
            return;
        }

        context.RequestAborted.ThrowIfCancellationRequested();
        context.Response.Headers.XContentTypeOptions = "nosniff";
        Stream? stream = open();
        if (stream is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        string? downloadName = displayName;
        if (downloadName is not null)
        {
            downloadName = new string(downloadName.Select(static value => char.IsControl(value) ? '_' : value).ToArray());
            if (ContentType(downloadName) != ContentType(name))
            {
                downloadName += Path.GetExtension(name);
            }
        }

        await Results.File(stream, ContentType(name), downloadName, enableRangeProcessing: true)
            .ExecuteAsync(context).ConfigureAwait(false);
    }
}
