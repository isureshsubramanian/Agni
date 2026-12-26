using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agni.Runtime;
using Agni.Web.Access;
using Microsoft.AspNetCore.Http;

namespace Agni.Web;

internal static class AnswerWriter
{
    private static readonly JsonSerializerOptions s_problem = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static async Task WriteAsync(HttpContext context, WebAnswer answer, bool head, CancellationToken cancellationToken)
    {
        HttpResponse response = context.Response;
        if (answer.RedirectTo is not null)
        {
            if (!IsInside(answer.RedirectTo))
            {
                throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("A redirect must stay inside the site."));
            }

            response.StatusCode = 303;
            response.Headers.Location = answer.RedirectTo;
            return;
        }

        if (answer.Status is < 200 or > 599)
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("The answer status is not a final status."));
        }

        response.StatusCode = answer.Status;
        if (answer.At is not null)
        {
            response.Headers.Location = answer.At;
        }

        if (answer.Status is 204 or 205 or 304)
        {
            return;
        }

        if (answer.Stream is not null)
        {
            response.ContentType = "application/octet-stream";
            response.Headers.ContentDisposition = "attachment; filename*=UTF-8''" + Uri.EscapeDataString(answer.Name ?? "file");
            if (!head)
            {
                await StreamAsync(context, answer.Stream, cancellationToken).ConfigureAwait(false);
            }

            return;
        }

        if (answer.Json is null && answer.Text is null && answer.JsonText is null)
        {
            if (answer.Status == 200)
            {
                response.StatusCode = 204;
            }

            return;
        }

        byte[] data = answer.Text is not null ? Encoding.UTF8.GetBytes(answer.Text)
            : answer.JsonText is not null ? Encoding.UTF8.GetBytes(answer.JsonText) : JsonSerializer.SerializeToUtf8Bytes(answer.Json);
        response.ContentType = answer.Text is not null ? answer.TextType ?? "text/plain; charset=utf-8" : "application/json; charset=utf-8";
        response.ContentLength = data.Length;
        if (!head)
        {
            await response.Body.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }
    }

    public static async Task WriteFileAsync(HttpContext context, StaticFile file, bool head, RequestTime time, TimeProvider clock)
    {
        if (file.Length is not null)
        {
            await StaticFileWriter.WriteAsync(context, file, head, time, clock).ConfigureAwait(false);
            return;
        }

        var content = new FileStream(file.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using ConfiguredAsyncDisposable closing = content.ConfigureAwait(false);
        long length = content.Length;
        HttpResponse response = context.Response;
        response.ContentType = file.ContentType;
        response.Headers.ContentSecurityPolicy = SafeHeaders.FilePolicy;
        response.ContentLength = length;
        if (!head)
        {
            await FileSender.SendAsync(content, length, response.Body, time, clock).ConfigureAwait(false);
        }
    }

    public static async Task WriteProblemAsync(HttpContext context, WebFailureException failure, string number)
    {
        HttpResponse response = context.Response;
        if (response.HasStarted)
        {
            context.Abort();
            return;
        }

        response.StatusCode = failure.Status;
        if (failure.RetryAfter > 0)
        {
            response.Headers.RetryAfter = failure.RetryAfter.ToString(CultureInfo.InvariantCulture);
        }

        if (failure.CloseConnection)
        {
            response.Headers.Connection = "close";
        }

        SignInPuzzle? puzzle = failure.Puzzle;
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new
        {
            type = "about:blank#" + failure.Kind,
            title = failure.Shown,
            status = failure.Status,
            number,
            problems = failure.Problems.Select(static problem => new { place = problem.Place, message = problem.Message }),
            puzzle = puzzle is null ? null : new { text = puzzle.Text, bits = puzzle.Bits, parts = puzzle.Parts, seconds = puzzle.Seconds },
        }, s_problem);
        response.ContentType = "application/problem+json; charset=utf-8";
        response.ContentLength = data.Length;
        if (HttpMethods.IsHead(context.Request.Method))
        {
            return;
        }

        try
        {
            await response.Body.WriteAsync(data, context.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or OperationCanceledException)
        {
            context.Abort();
        }
    }

    private static async Task StreamAsync(HttpContext context, Func<Stream, CancellationToken, Task> stream, CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration cut = cancellationToken.UnsafeRegister(static request => AbortStarted((HttpContext)request!), context);
        ContainedStop? stop = await Task.Run(() => ContainedWork.Run(() => stream(context.Response.Body, cancellationToken)), CancellationToken.None).ConfigureAwait(false);
        if (stop is not null)
        {
            throw new WebFailureException(500, "stopped", "Something went wrong", new InvalidOperationException(stop.Message));
        }

        cancellationToken.ThrowIfCancellationRequested();
    }

    private static void AbortStarted(HttpContext context)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
        }
    }

    private static bool IsInside(string address) =>
        address.StartsWith('/') && !address.StartsWith("//", StringComparison.Ordinal) && !address.StartsWith("/\\", StringComparison.Ordinal)
        && address.All(static letter => letter is > ' ' and < (char)127);
}
