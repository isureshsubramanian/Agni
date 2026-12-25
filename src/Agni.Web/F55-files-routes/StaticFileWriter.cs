using System.Globalization;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class StaticFileWriter
{
    private const int TagLength = 32;

    public static async Task WriteAsync(HttpContext context, StaticFile file, bool head, RequestTime time, TimeProvider clock)
    {
        FileStream opened = Open(file) ?? throw Gone(file, "it is missing, or it or its folder became a link");
        await using (opened.ConfigureAwait(false))
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;
            long length = file.Length!.Value;
            string tag = "\"" + file.Hash![..TagLength] + "\"";
            bool same = Matches(request.Headers.IfNoneMatch.ToString(), tag);
            string asked = request.Headers.Range.ToString();
            string ifRange = request.Headers.IfRange.ToString();
            Part? part = !same && asked.Length > 0 && (ifRange.Length == 0 || string.Equals(ifRange, tag, StringComparison.Ordinal)) ? Range(asked, length) : null;
            long start = part is { Fits: true } ? part.Start : 0;
            long count = part is { Fits: true } ? part.Count : length;
            using var content = new BuiltContent(opened, file);
            if (!await content.StartAtAsync(start, time.Token).ConfigureAwait(false))
            {
                throw Changed(file);
            }

            response.Headers.ETag = tag;
            response.Headers.AcceptRanges = "bytes";
            response.Headers.CacheControl = file.Access is null or { Public: true } ? "no-cache" : "private, no-cache";
            response.Headers.ContentSecurityPolicy = SafeHeaders.FilePolicy;
            if (same)
            {
                response.StatusCode = StatusCodes.Status304NotModified;
                return;
            }

            response.ContentType = file.ContentType;
            string whole = length.ToString(CultureInfo.InvariantCulture);
            if (part is { Fits: false })
            {
                response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                response.Headers.ContentRange = new ContentRangeHeaderValue(length).ToString();
                response.ContentLength = 0;
                return;
            }

            if (part is not null)
            {
                response.StatusCode = StatusCodes.Status206PartialContent;
                response.Headers.ContentRange = "bytes " + start.ToString(CultureInfo.InvariantCulture) + "-" + (start + count - 1).ToString(CultureInfo.InvariantCulture) + "/" + whole;
            }

            response.ContentLength = count;
            if (!head)
            {
                await FileSender.SendAsync(content.ReadAsync, count, response.Body, time, clock).ConfigureAwait(false);
            }
        }
    }

    internal static WebFailureException Changed(StaticFile file) => Gone(file, "it changed after the build");

    internal static Part? Range(string asked, long length)
    {
        const string Unit = "bytes=";
        if (!asked.StartsWith(Unit, StringComparison.Ordinal) || asked.Contains(',', StringComparison.Ordinal))
        {
            return null;
        }

        string spec = asked[Unit.Length..].Trim();
        int dash = spec.IndexOf('-', StringComparison.Ordinal);
        if (dash < 0)
        {
            return null;
        }

        string first = spec[..dash];
        string last = spec[(dash + 1)..];
        if (first.Length == 0)
        {
            if (Number(last) is not { } tail)
            {
                return null;
            }

            long size = Math.Min(tail, length);
            return size == 0 ? new Part(false, 0, 0) : new Part(true, length - size, size);
        }

        if (Number(first) is not { } from)
        {
            return null;
        }

        if (from >= length)
        {
            return new Part(false, 0, 0);
        }

        long? end = last.Length == 0 ? length - 1 : Number(last);
        return end is not { } to || to < from ? null : new Part(true, from, Math.Min(to, length - 1) - from + 1);
    }

    private static long? Number(string text) =>
        text.Length is > 0 and <= 18 && text.All(char.IsAsciiDigit) ? long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture) : null;

    private static bool Matches(string header, string tag) =>
        header.Length > 0 && header.Split(',').Select(static item => item.Trim()).Any(item => item == "*" || string.Equals(item, tag, StringComparison.Ordinal) || string.Equals(item, "W/" + tag, StringComparison.Ordinal));

    private static FileStream? Open(StaticFile file)
    {
        if (file.Folder is not { Length: > 0 } folder || !Directory.Exists(folder) || new DirectoryInfo(folder).LinkTarget is not null)
        {
            return null;
        }

        return OperatingSystem.IsWindows() ? WindowsFile.OpenWithoutLinks(file.FilePath) : UnixFile.OpenWithoutLinks(file.FilePath);
    }

    private static WebFailureException Gone(StaticFile file, string why) =>
        new(404, "not-found", "There is nothing at this address", new InvalidOperationException("the static file " + file.Address + " is not served because " + why));

    internal sealed record Part(bool Fits, long Start, long Count);
}
