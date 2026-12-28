using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class Pipeline(Settings settings, AddressBook book, People people, VisitorLimits limits, CopyPool copies, IEventLog log, int port)
{
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        string number = RandomNumberGenerator.GetString(Letters, 4) + "-" + RandomNumberGenerator.GetString(Letters, 4);
        long begin = Stopwatch.GetTimestamp();
        Happening happening = new(Events.Answered) { Request = number, From = context.Connection.RemoteIpAddress?.ToString() ?? "" };
        Proof proof = new();
        Refusal? refusal;
        Reply? reply = null;
        IDisposable? place = null;
        SiteAddress? address = null;
        using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeLimit.CancelAfter(TimeSpan.FromSeconds(settings.RequestSeconds));
        try
        {
            (refusal, address, TestPerson? person) = JudgeHead(context, proof);
            happening = happening with { Address = address?.Name ?? "", Who = person?.Name ?? "" };
            if (refusal is null && address is not null)
            {
                refusal = limits.TakePlace(context.Connection.RemoteIpAddress, person?.Name ?? "", out place);
                if (refusal is null)
                {
                    proof.Passed(Checks.Place);
                    (refusal, reply) = await WorkAsync(context, address, person, proof, timeLimit.Token).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            refusal = new Refusal(503, "This took too long. Please try again.", Events.LimitReached, "request time", CloseConnection: true);
        }
        catch (OperationCanceledException)
        {
            context.Response.StatusCode = StatusCodes.Status499ClientClosedRequest;
            refusal = new Refusal(StatusCodes.Status499ClientClosedRequest, "", Events.LimitReached, "the connection ended before the answer", CloseConnection: true);
        }
        catch (BusyException problem)
        {
            refusal = new Refusal(503, "This website is busy. Please try again.", Events.LimitReached, problem.Message, RetryAfterSeconds: 5);
        }
        catch (BadHttpRequestException problem)
        {
            refusal = problem.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? new Refusal(413, "This is too large.", Events.LimitReached, "body size", CloseConnection: true)
                : new Refusal(problem.StatusCode, "The request was not clear.", Events.RequestNotClear, "body", CloseConnection: true);
        }
        finally
        {
            place?.Dispose();
        }

        if (refusal is null && (reply is null || !proof.Complete))
        {
            refusal = new Refusal(500, "Something went wrong.", Events.ProgramFailed, proof.Complete ? "no answer" : "a check was left out");
        }

        await SendAsync(context, address, refusal, reply, number).ConfigureAwait(false);
        log.Write(happening with
        {
            Kind = refusal?.Kind ?? Events.Answered,
            Status = context.Response.StatusCode,
            Detail = refusal?.Detail ?? "",
            Milliseconds = (long)Stopwatch.GetElapsedTime(begin).TotalMilliseconds,
        });
    }

    private (Refusal? Refusal, SiteAddress? Address, TestPerson? Person) JudgeHead(HttpContext context, Proof proof)
    {
        if (RequestCheck.Judge(context, port) is { } notClear)
        {
            return (notClear, null, null);
        }

        proof.Passed(Checks.Request);
        TestPerson? person = people.Find(context.Request);
        if (limits.Enter(context.Connection.RemoteIpAddress, person?.Name ?? "") is { } tooMany)
        {
            return (tooMany, null, person);
        }

        proof.Passed(Checks.Rate);
        if (book.Find(context.Request.Method, context.Request.Path.Value ?? "") is not { } address)
        {
            return (new Refusal(404, "This address does not exist.", Events.NoSuchAddress), null, person);
        }

        proof.Passed(Checks.Address);
        if (People.Judge(address, person) is { } notAllowed)
        {
            return (notAllowed, address, person);
        }

        proof.Passed(Checks.Access);
        if (BrowserProtection.JudgeOrigin(context.Request, port) is { } foreign)
        {
            return (foreign, address, person);
        }

        proof.Passed(Checks.Origin);
        if (!log.CanWrite && !HttpMethods.IsGet(address.Method))
        {
            return (new Refusal(503, "Changes are not possible at the moment.", Events.LogNotWritten), address, person);
        }

        return (null, address, person);
    }

    private async Task<(Refusal? Refusal, Reply? Reply)> WorkAsync(HttpContext context, SiteAddress address, TestPerson? person, Proof proof, CancellationToken cancellationToken)
    {
        int most = Math.Min(address.MostBytes, settings.BodyBytes);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = most;
        }

        ArrayBufferWriter<byte> body = new();
        int read;
        while ((read = await context.Request.Body.ReadAsync(body.GetMemory(4096), cancellationToken).ConfigureAwait(false)) > 0)
        {
            body.Advance(read);
            if (body.WrittenCount > most)
            {
                return (new Refusal(413, "This is too large.", Events.LimitReached, "body size", CloseConnection: true), null);
            }
        }

        DataResult data = DataCheck.CheckTaken(body.WrittenMemory, address.Takes);
        if (data.Refusal is not null)
        {
            return (data.Refusal, null);
        }

        proof.Passed(Checks.Data);
        return (null, await copies.AskAsync(new Question(address.Name, person?.Name ?? "", data.Clean), cancellationToken).ConfigureAwait(false));
    }

    private async Task SendAsync(HttpContext context, SiteAddress? address, Refusal? refusal, Reply? reply, string number)
    {
        if (context.RequestAborted.IsCancellationRequested || context.Response.HasStarted)
        {
            return;
        }

        string text;
        if (refusal is null && reply is not null && address is not null)
        {
            (string clean, bool right, string detail) = DataCheck.CheckGiven(reply.Body, address.Gives);
            text = clean;
            context.Response.StatusCode = right ? reply.Status : 500;
            if (!right || Encoding.UTF8.GetByteCount(clean) > settings.AnswerBytes)
            {
                refusal = new Refusal(500, "Something went wrong.", Events.ProgramFailed, detail);
                log.Write(new Happening(Events.ProgramFailed) { Request = number, Address = address.Name, Detail = right ? "the answer is too large" : detail });
                text = "";
            }
        }
        else
        {
            text = "";
        }

        if (refusal is not null)
        {
            context.Response.StatusCode = refusal.Status;
            text = JsonSerializer.Serialize(new Failure(refusal.Status, refusal.Sentence, number), FailureJson.Default.Failure);
            if (refusal.CloseConnection)
            {
                context.Response.Headers.Connection = "close";
            }

            if (refusal.RetryAfterSeconds is { } wait)
            {
                context.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        BrowserProtection.AddHeaders(context.Response, address?.Access == SiteAddress.Everybody && refusal is null);
        context.Response.Headers["X-Request-Number"] = number;
        context.Response.ContentType = refusal is null ? "application/json; charset=utf-8" : "application/problem+json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        context.Response.ContentLength = bytes.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
        {
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        }
    }
}
