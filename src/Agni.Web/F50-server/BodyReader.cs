using System.Buffers;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Agni.Web;

internal static partial class BodyReader
{
    private const string UploadPrefix = "image/";

    private static readonly UTF8Encoding s_strictText = new(false, true);

    public static void RefuseBody(HttpRequest request)
    {
        if (request.ContentLength > 0 || request.Headers.TransferEncoding.Count > 0)
        {
            throw new WebFailureException(400, "bad-request", "This address takes no body");
        }
    }

    public static async Task<object?> ReadAsync(WebRoute route, ValueShape? shape, HttpContext context, RouteLimits limits, Func<string> newUpload, CancellationToken cancellationToken)
    {
        HttpRequest request = context.Request;
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = limits.Body + (limits.Body / 8) + 65536;
        }

        if (route.Body == BodyKind.None)
        {
            RefuseBody(request);
            return null;
        }

        if (request.Headers.ContentEncoding.Count > 0)
        {
            throw new WebFailureException(415, "packed", "Packed bodies are not accepted");
        }

        CheckType(route.Body, request.ContentType ?? string.Empty);
        if (request.ContentLength > limits.Body)
        {
            throw TooLarge();
        }

        if (route.Body == BodyKind.File)
        {
            return await SaveAsync(request.Body, context, limits, newUpload(), cancellationToken).ConfigureAwait(false);
        }

        byte[] data = await ReadAllAsync(request.Body, context, limits, cancellationToken).ConfigureAwait(false);
        if (route.Body == BodyKind.Upload)
        {
            return data;
        }

        var problems = new List<InputProblem>();
        object? value;
        if (route.Body == BodyKind.Form)
        {
            string text;
            try
            {
                text = s_strictText.GetString(data);
            }
            catch (ArgumentException)
            {
                throw new WebFailureException(400, "bad-text", "The body is not UTF-8");
            }

            value = FormBodyReader.Read(text, shape!, problems);
        }
        else
        {
            value = JsonBodyReader.Read(data, shape!, limits, problems);
        }

        if (problems.Count > 0)
        {
            throw new WebFailureException(400, "wrong-input", "The input is not right") { Problems = [.. problems.Take(JsonBodyReader.MostProblems)] };
        }

        return value;
    }

    private static void CheckType(BodyKind body, string type)
    {
        string wanted = body switch
        {
            BodyKind.Json => "application/json",
            BodyKind.Form => "application/x-www-form-urlencoded",
            _ => UploadPrefix,
        };
        int semicolon = type.IndexOf(';', StringComparison.Ordinal);
        string main = (semicolon < 0 ? type : type[..semicolon]).Trim().ToLowerInvariant();
        string rest = semicolon < 0 ? "charset=utf-8" : type[(semicolon + 1)..].Trim().Replace("\"", string.Empty, StringComparison.Ordinal).ToLowerInvariant();
        bool fits = body is BodyKind.Upload or BodyKind.File
            ? main.StartsWith(UploadPrefix, StringComparison.Ordinal)
            : string.Equals(main, wanted, StringComparison.Ordinal) && string.Equals(rest, "charset=utf-8", StringComparison.Ordinal);
        if (!fits)
        {
            throw new WebFailureException(415, "wrong-type", "The body must be " + wanted);
        }
    }

    private static async Task<byte[]> ReadAllAsync(Stream body, HttpContext context, RouteLimits limits, CancellationToken cancellationToken)
    {
        using var memory = new MemoryStream();
        byte[] buffer = new byte[16384];
        int count;
        while ((count = await NextAsync(body, buffer, context, cancellationToken).ConfigureAwait(false)) > 0)
        {
            await memory.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
            if (memory.Length > limits.Body)
            {
                throw TooLarge();
            }
        }

        return memory.ToArray();
    }

    private static async Task<string> SaveAsync(Stream body, HttpContext context, RouteLimits limits, string path, CancellationToken cancellationToken)
    {
        var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.Asynchronous);
        byte[] buffer = ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            await using (file.ConfigureAwait(false))
            {
                long total = 0;
                int count;
                while ((count = await NextAsync(body, buffer, context, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    total += count;
                    if (total > limits.Body)
                    {
                        throw TooLarge();
                    }

                    await file.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
            }

            return path;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static async Task<int> NextAsync(Stream body, byte[] buffer, HttpContext context, CancellationToken cancellationToken)
    {
        try
        {
            return await body.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is not (OperationCanceledException or BadHttpRequestException))
        {
            context.Response.Headers.Connection = "close";
            throw new WebFailureException(400, "bad-request", "The request is not clear", problem) { CloseConnection = true };
        }
    }

    private static WebFailureException TooLarge() => new(413, "too-large", "The request is too large");
}
