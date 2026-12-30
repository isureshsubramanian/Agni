using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agni.Observability;
using AgniWatch;
using AgniWatch.Live;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;

namespace AgniWeb.Front;

internal sealed partial class Pipeline(Settings settings, AddressBook book, People people, VisitorLimits limits, CopyPool copies, Vitals vitals, TrapAlarms traps, IEventLog log, int port)
{
    private const long WrappingOfPieces = 8;
    private const string Letters = "23456789ABCDEFGHJKMNPQRSTVWXYZ";

    internal AccountRoutes? Accounts { get; init; }

    internal Func<Proof> NewProof { get; init; } = static () => new Proof();

    public async Task HandleAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        VisitorLimits.Arrived(context);
        bool own = vitals.IsOwnVisit(context.Request);
        using var measurement = own ? null : Signals.Request?.Begin();
        string number = RandomNumberGenerator.GetString(Letters, 4) + "-" + RandomNumberGenerator.GetString(Letters, 4);
        long begin = Stopwatch.GetTimestamp();
        Happening happening = new(Events.Answered) { Request = number, From = context.Connection.RemoteIpAddress?.ToString() ?? "" };
        Proof proof = NewProof();
        Refusal? refusal;
        Reply? reply = null;
        IDisposable? place = null;
        SiteAddress? address = null;
        string? trap = people.TrapIn(context.Request);
        using CancellationTokenSource timeLimit = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        timeLimit.CancelAfter(TimeSpan.FromSeconds(settings.RequestSeconds));
        try
        {
            (refusal, address, TestPerson? person) = await JudgeHeadAsync(context, proof, own, timeLimit.Token).ConfigureAwait(false);
            happening = happening with { Address = address?.Name ?? "", Who = people.NumberOf(person) };
            refusal = LeaveBodyUnread(context, refusal);
            if (refusal is null && address is not null)
            {
                refusal = ReferenceEquals(address, Vitals.Health) ? null
                    : person is not null && AccountRoutes.IsSessionControl(address) ? limits.TakeControl(person.Name, out place)
                    : limits.TakePlace(context.Connection.RemoteIpAddress, person?.Name ?? "", out place);
                refusal = LeaveBodyUnread(context, refusal);
                if (refusal is null)
                {
                    proof.Passed(Checks.Place);
                    (refusal, reply) = Accounts is not null && person is not null && !AccountRoutes.Own(address)
                        && !ReferenceEquals(address, Vitals.Health)
                        ? await GuardedAsync(Accounts, context, address, person, proof, timeLimit.Token).ConfigureAwait(false)
                        : await WorkAsync(context, address, person, proof, timeLimit.Token).ConfigureAwait(false);
                }
            }
        }
        catch (AccessEndedException)
        {
            refusal = new Refusal(403, MayBeDone(address, proof)
                ? "Access ended. This change may have been made. Check before trying again."
                : "Access ended. Sign in again to continue.", Events.NotAllowed, "access ended during work", CloseConnection: true);
        }
        catch (OperationCanceledException) when (!context.RequestAborted.IsCancellationRequested)
        {
            refusal = MayBeDone(address, proof)
                ? new Refusal(503, "This took too long. The change may have been made. Look first before you try again.", Events.LimitReached, "request time, the change may have been made", CloseConnection: true)
                : new Refusal(503, "This took too long. Please try again.", Events.LimitReached, "request time", CloseConnection: true);
        }
        catch (Exception problem) when (VisitorLeft(context, problem))
        {
            refusal = Left(address, proof);
        }
        catch (LogUnusableException)
        {
            refusal = NoLog;
        }
        catch (BusyException problem)
        {
            refusal = new Refusal(503, "This website is busy. Please try again.", Events.LimitReached, problem.Message, RetryAfterSeconds: 5);
        }
        catch (BadHttpRequestException problem)
        {
            refusal = problem.StatusCode == StatusCodes.Status413PayloadTooLarge
                ? new Refusal(413, "This is too large.", Events.LimitReached, problem.Message == CopyPool.TooLarge ? problem.Message : "body size", CloseConnection: true)
                : new Refusal(problem.StatusCode, "The request was not clear.", Events.RequestNotClear, "body", CloseConnection: true);
        }
        catch (Exception problem)
        {
            refusal = LeaveBodyUnread(context, Failed(problem));
        }
        finally
        {
            place?.Dispose();
        }

        if (refusal is null && (reply is null || !proof.Complete))
        {
            refusal = new Refusal(500, "Something went wrong.", Events.ProgramFailed, proof.Complete ? "no answer" : "a check was left out");
        }

        if (refusal is null)
        {
            proof.Step(proof.WasAsked ? Proof.Program : Proof.Health);
        }
        else
        {
            proof.Refused();
        }

        (refusal, string detail) = await SendSafelyAsync(context, address, proof, refusal, reply, number).ConfigureAwait(false);
        proof.Step(Proof.Sending);
        if (own)
        {
            return;
        }

        Happening outcome = happening with
        {
            Kind = refusal?.Kind ?? Events.Answered,
            Status = refusal?.Status ?? context.Response.StatusCode,
            Detail = refusal?.Detail ?? detail,
            Milliseconds = (long)Stopwatch.GetElapsedTime(begin).TotalMilliseconds,
        };
        Measure(outcome, address, proof, refusal);
        await WriteLogAsync(outcome).ConfigureAwait(false);
        if (trap is not null)
        {
            traps.Tell(happening with { Kind = Events.TrapUsed, Address = (address ?? book.Find(context.Request))?.Name ?? "", Detail = trap });
        }

        measurement?.Finish(outcome.Status switch
        {
            499 => OperationOutcome.Cancelled,
            >= 500 => OperationOutcome.Failed,
            >= 400 => OperationOutcome.Refused,
            _ => OperationOutcome.Completed,
        });
    }

    private void Measure(Happening happening, SiteAddress? address, Proof proof, Refusal? refusal)
    {
        TimeSpan all = TimeSpan.Zero, own = TimeSpan.Zero;
        foreach (Taken step in proof.Steps)
        {
            vitals.Meter.Step(step.Name, step.Time, step.Refused);
            all += step.Time;
            own += step.Name is Proof.Receiving or Proof.Sending ? TimeSpan.Zero : step.Time;
        }

        int answered = happening.Status;
        LiveResult result = ReferenceEquals(address, Vitals.Health) || refusal?.Kind == Events.VisitorLeft ? LiveResult.NotJudged
            : refusal is null ? LiveResult.Answered
            : answered >= 500 && proof.Working != Proof.Receiving ? LiveResult.Failed
            : LiveResult.Refused;
        vitals.Meter.Count(address?.Name ?? LiveMeter.Other, result, own, replyDue: happening.Kind == Events.Answered);
        if (result == LiveResult.Failed || result == LiveResult.Answered && own.TotalMilliseconds > vitals.Meter.Target.Milliseconds)
        {
            vitals.Meter.Keep(new LiveTrace(happening.Request, DateTimeOffset.UtcNow, address?.Name ?? LiveMeter.Other, answered, all.TotalMilliseconds,
                [.. proof.Steps.GroupBy(static step => step.Name).Select(static one => new LivePart(one.Key, one.Sum(static step => step.Time.TotalMilliseconds)))]));
        }
    }

    private static bool MayBeDone(SiteAddress? address, Proof proof) => proof.WasAsked && address is not null && !HttpMethods.IsGet(address.Method);

    private static Refusal Left(SiteAddress? address, Proof proof) =>
        new(499, "The visitor left.", Events.VisitorLeft, MayBeDone(address, proof) ? "the visitor left, the change may have been made" : "the visitor left");

    private static bool VisitorLeft(HttpContext context, Exception problem) =>
        context.RequestAborted.IsCancellationRequested && problem is (OperationCanceledException or IOException);

    private static Refusal Failed(Exception problem) =>
        new(500, "Something went wrong.", Events.ProgramFailed, "unexpected " + problem.GetType().Name, CloseConnection: true);

    private static Refusal? LeaveBodyUnread(HttpContext context, Refusal? refusal)
    {
        if (refusal is null || context.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false })
        {
            return refusal;
        }

        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = 0;
        }

        return refusal with { CloseConnection = true };
    }

    private async Task<(Refusal? Refusal, string Detail)> SendSafelyAsync(HttpContext context, SiteAddress? address, Proof proof, Refusal? refusal, Reply? reply, string number)
    {
        try
        {
            return await SendAsync(context, address, proof, refusal, reply, number).ConfigureAwait(false);
        }
        catch (Exception problem) when (VisitorLeft(context, problem))
        {
            return (Left(address, proof), "");
        }
        catch (Exception problem)
        {
            Refusal failed = Failed(problem);
            await SendFailureAsync(context, address, proof, failed, number).ConfigureAwait(false);
            return (refusal is null ? failed : failed with { Detail = $"{refusal.Detail}, then {failed.Detail}" }, "");
        }
    }

    private async Task SendFailureAsync(HttpContext context, SiteAddress? address, Proof proof, Refusal failed, string number)
    {
        if (context.Response.HasStarted)
        {
            context.Abort();
            return;
        }

        try
        {
            context.Response.Clear();
            await SendAsync(context, address, proof, failed, null, number).ConfigureAwait(false);
        }
        catch (Exception)
        {
            context.Abort();
        }
    }

    private async Task WriteLogAsync(Happening happening)
    {
        try
        {
            log.Write(happening);
        }
        catch (Exception)
        {
            await Console.Error.WriteLineAsync("The security log cannot be written.").ConfigureAwait(false);
        }
    }

    private async Task<(Refusal? Refusal, SiteAddress? Address, TestPerson? Person)> JudgeHeadAsync(
        HttpContext context, Proof proof, bool own, CancellationToken cancellationToken)
    {
        if (RequestCheck.Judge(context, port) is { } notClear)
        {
            return (limits.Enter(context.Connection.RemoteIpAddress, "") ?? notClear, null, null);
        }

        proof.Passed(Checks.Request);
        SwitchState switches = Switches?.Now ?? SwitchState.Clear;
        TestPerson? person = switches.KeysOff || own || Accounts is not null ? null : people.Find(context.Request);
        if (Accounts is not null && !own)
        {
            if (context.Request.Headers.ContainsKey("Authorization") || CookieReader.Read(context.Request).Reason is not null)
            {
                return (new Refusal(401, "Sign in to continue.", Events.NotSignedIn), null, null);
            }

            if (!switches.KeysOff && switches.JudgeNetwork(context) is null && BrowserProtection.JudgeOrigin(context.Request, port) is null)
            {
                person = await Accounts.ResolveAsync(context, cancellationToken).ConfigureAwait(false);
            }
        }
        if (!own && limits.Enter(context.Connection.RemoteIpAddress, person?.Name ?? "") is { } tooMany)
        {
            return (tooMany, null, person);
        }

        proof.Passed(Checks.Rate);
        if (!vitals.Memory.HasRoom())
        {
            return (new Refusal(503, "This website is busy. Please try again.", Events.LimitReached, "memory", RetryAfterSeconds: 5), null, person);
        }

        proof.Passed(Checks.Memory);
        if (JudgeSwitches(context, switches, person) is { } switched)
        {
            return (switched, null, person);
        }

        proof.Passed(Checks.Switches);
        if (!switches.KeysOff && People.JudgeKey(context.Request, person) is { } wrongKey)
        {
            return (wrongKey, null, person);
        }

        proof.Passed(Checks.Key);
        SiteAddress? builtIn = Accounts is null ? null : AccountRoutes.Find(context);
        if ((builtIn ?? book.Find(context.Request)) is not { } address)
        {
            return (book.JudgeMissing(context.Request, person), null, person);
        }

        proof.Passed(Checks.Address);
        if ((switches.KeysOff && address.Access != SiteAddress.Everybody ? SwitchState.NoKeys : People.Judge(address, person)) is { } notAllowed)
        {
            return (notAllowed, address, person);
        }

        proof.Passed(Checks.Access);
        if (BrowserProtection.JudgeOrigin(context.Request, port) is { } foreign)
        {
            return (foreign, address, person);
        }

        proof.Passed(Checks.Origin);
        return (JudgeLog(address, proof), address, person);
    }

    private Refusal? JudgeLog(SiteAddress address, Proof proof)
    {
        if (HttpMethods.IsGet(address.Method) || log.CheckNow())
        {
            return null;
        }

        proof.Working = Proof.Log;
        return NoLog;
    }

    private static Refusal AccountDenied { get; } = new(403, "The account request could not be completed.", Events.NotAllowed, "account request refused");

    private static Refusal NoLog { get; } = new(503, "Changes are not possible at the moment.", Events.LogNotWritten);

    private static async Task<(Refusal? Refusal, ArrayBufferWriter<byte> Body)> ReadBodyAsync(HttpContext context, int most, CancellationToken cancellationToken)
    {
        ArrayBufferWriter<byte> body = new();
        try
        {
            int read;
            while ((read = await context.Request.Body.ReadAsync(body.GetMemory(4096), cancellationToken).ConfigureAwait(false)) > 0)
            {
                body.Advance(read);
                if (body.WrittenCount > most)
                {
                    return (new Refusal(413, "This is too large.", Events.LimitReached, "body size", CloseConnection: true), body);
                }
            }
        }
        catch (IOException problem) when (problem is not BadHttpRequestException && !context.RequestAborted.IsCancellationRequested)
        {
            return (new Refusal(400, "The request was not clear.", Events.RequestNotClear, "body", CloseConnection: true), body);
        }

        return (null, body);
    }

    private Task<(Refusal? Refusal, Reply? Reply)> GuardedAsync(AccountRoutes accounts, HttpContext context,
        SiteAddress address, TestPerson person, Proof proof, CancellationToken cancellationToken)
    {
        byte[] fingerprint = AccountRoutes.SessionFingerprint(context);
        var ip = context.Connection.RemoteIpAddress;
        string method = context.Request.Method;
        string number = people.PlaceOf(person);
        bool Allowed()
        {
            SwitchState state = Switches?.Now ?? SwitchState.Clear;
            return !state.KeysOff && state.JudgeNetwork(ip, method) is null && state.JudgePerson(number) is null;
        }

        async Task<bool> CheckAsync(CancellationToken stop) => Allowed()
            && await accounts.ActiveAsync(fingerprint, person, stop).ConfigureAwait(false) && Allowed();

        return accounts.Running.RunAsync(person, fingerprint, CheckAsync,
            stop => WorkAsync(context, address, person, proof, stop), cancellationToken);
    }

    private async Task<(Refusal? Refusal, Reply? Reply)> WorkAsync(HttpContext context, SiteAddress address, TestPerson? person, Proof proof, CancellationToken cancellationToken)
    {
        ServiceRoute? route = book.Services?.Find(address);
        bool upload = route?.Verb == ServiceVerb.Upload;
        if (upload && !string.Equals(context.Request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
        {
            return (LeaveBodyUnread(context, new Refusal(415, "Send one file as application/octet-stream.",
                Events.WrongData, "file type", CloseConnection: true)), null);
        }

        if (!upload && DataCheck.JudgeType(context.Request) is { } wrongType)
        {
            return (LeaveBodyUnread(context, wrongType), null);
        }

        int most = Math.Min(address.MostBytes, settings.BodyBytes);
        if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = context.Request.ContentLength is null ? (most * WrappingOfPieces) + 1024 : most;
        }

        proof.Working = Proof.Receiving;
        (Refusal? unread, ArrayBufferWriter<byte> body) = await ReadBodyAsync(context, most, cancellationToken).ConfigureAwait(false);
        if (unread is not null)
        {
            return (unread, null);
        }

        proof.Working = null;
        proof.Step(Proof.Receiving);

        if (RequestCheck.JudgeEnd(context) is { } wrongEnd)
        {
            return (wrongEnd, null);
        }

        if (Accounts is not null && AccountRoutes.Own(address))
        {
            proof.Passed(Checks.Data);
            bool Allowed(TestPerson? actor) => proof.Complete && Switches?.Now.KeysOff != true
                && JudgeBeforeWork(context, address, actor, proof) is null;
            if (!proof.Complete)
            {
                return (ActionReads.InvalidAnswer, null);
            }

            if (JudgeBeforeWork(context, address, person, proof) is { } stop)
            {
                return (stop, null);
            }

            if (Switches?.Now.KeysOff == true && address.Method != "GET")
            {
                return (SwitchState.NoKeys, null);
            }

            try
            {
                Reply? result = await Accounts.ServeAsync(context, address, person, body.WrittenMemory, Allowed, cancellationToken).ConfigureAwait(false);
                return result is null ? (AccountDenied, null) : (null, result);
            }
            catch (Exception error) when (error is JsonException or FormatException or InvalidDataException)
            {
                return (AccountDenied, null);
            }
        }

        DataResult data = upload ? new DataResult("", null)
            : address.Method == "GET" && address.Takes.Count == 1
            ? DataCheck.CheckNumber(context.Request.Path.Value ?? "", address.Takes[0])
            : DataCheck.CheckTaken(body.WrittenMemory, address.Takes);
        if (data.Refusal is not null)
        {
            return (data.Refusal, null);
        }

        proof.Passed(Checks.Data);
        if (!proof.Complete)
        {
            return (new Refusal(500, "Something went wrong.", Events.ProgramFailed, "a check was left out"), null);
        }

        if (JudgeBeforeWork(context, address, person, proof) is { } unavailable)
        {
            return (unavailable, null);
        }

        if (ReferenceEquals(address, Vitals.Health))
        {
            return await TellHealthAsync(vitals.IsOwnVisit(context.Request), cancellationToken).ConfigureAwait(false);
        }

        Refusal? stopped = null;
        bool MayAsk()
        {
            proof.Step(Proof.Waiting);
            stopped = JudgeBeforeWork(context, address, person, proof);
            return proof.WasAsked = stopped is null;
        }

        try
        {
            Reply? answer = null;
            if (route is null or { Verb: ServiceVerb.Call })
            {
                answer = await copies.AskAsync(new Question(address.Name, person?.Name ?? "", data.Clean), MayAsk, cancellationToken).ConfigureAwait(false);
                if (answer is null or { Action: null, Status: >= 400 })
                {
                    return (null, answer);
                }
            }

            if (route is not null && book.Services is { } services)
            {
                if (route.Verb == ServiceVerb.Call && answer is not { Action: not null, Status: 200, Body.Length: 0 })
                {
                    return (ActionReads.InvalidAnswer, null);
                }

                if (services.Request(route, person, context.Request.Headers, body.WrittenCount, answer?.Action) is not { } request)
                {
                    return route.Verb == ServiceVerb.Call ? (ActionReads.InvalidAnswer, null)
                        : (new Refusal(400, "Check the file or request number.", Events.WrongData, "operation input"), null);
                }

                if (Accounts is not null && person is not null
                    && !await Accounts.ActiveAsync(AccountRoutes.SessionFingerprint(context), person, cancellationToken).ConfigureAwait(false))
                {
                    return (AccountDenied, null);
                }

                if (JudgeBeforeWork(context, address, person, proof) is { } prohibited)
                {
                    return (prohibited, null);
                }

                proof.WasAsked = true;
                var serviceReply = await services.AnswerAsync(route, request, body.WrittenMemory, proof, cancellationToken).ConfigureAwait(false);
                return JudgeBeforeWork(context, address, person, proof) is { } closed ? (closed, null) : serviceReply;
            }

            if (answer is null)
            {
                return (ActionReads.InvalidAnswer, null);
            }

            if (book.Reads is not { } reads || !reads.Handles(address))
            {
                return answer.Action is null ? (null, answer) : (ActionReads.InvalidAnswer, null);
            }

            if (JudgeBeforeWork(context, address, person, proof) is { } blocked)
            {
                return (blocked, null);
            }

            if (Accounts is not null && person is not null
                && !await Accounts.ActiveAsync(AccountRoutes.SessionFingerprint(context), person, cancellationToken).ConfigureAwait(false))
            {
                return (AccountDenied, null);
            }

            string? guestProof = context.Request.Headers["Agni-Guest-Proof"] is [{ } value] ? value : null;
            var result = await reads.AnswerAsync(address, person, data.Clean, answer, guestProof, cancellationToken).ConfigureAwait(false);
            return JudgeBeforeWork(context, address, person, proof) is { } changed ? (changed, null) : result;
        }
        catch (LogUnusableException) when (stopped is not null)
        {
            return (stopped, null);
        }
    }

    private async Task<(Refusal? Refusal, Reply? Reply)> TellHealthAsync(bool own, CancellationToken cancellationToken)
    {
        bool works = own
            ? await copies.AskAsync(Vitals.OwnQuestion, static () => true, cancellationToken).ConfigureAwait(false) is { Status: 200, Action: null }
            : vitals.Healthy;
        return works
            ? (null, new Reply(200, "{\"healthy\":true}"))
            : (new Refusal(503, "This website does not work at the moment.", Events.Answered, "not healthy"), null);
    }

    private async Task<(Refusal? Refusal, string Detail)> SendAsync(HttpContext context, SiteAddress? address, Proof proof, Refusal? refusal, Reply? reply, string number)
    {
        if (context.RequestAborted.IsCancellationRequested)
        {
            return (refusal ?? Left(address, proof), "");
        }

        if (context.Response.HasStarted)
        {
            return (refusal, "");
        }

        string text = "";
        string detail = "";
        if (refusal is null && reply is not null && address is not null)
        {
            (refusal, text, detail) = AccountRoutes.Own(address)
                ? (null, reply.Body, "") : JudgeReply(reply, address);
            proof.Step(Proof.Answer, refused: refusal is not null);
            context.Response.StatusCode = refusal?.Status ?? reply.Status;
        }

        if (refusal is not null)
        {
            context.Response.StatusCode = refusal.Status;
            text = JsonSerializer.Serialize(new Failure(refusal.Status, refusal.Sentence, number), FailureJson.Default.Failure);
            if (refusal.CloseConnection || context.Features.Get<IHttpRequestBodyDetectionFeature>()?.CanHaveBody == true)
            {
                context.Response.Headers.Connection = "close";
            }

            if (Accounts is null && refusal.Status == StatusCodes.Status401Unauthorized)
            {
                context.Response.Headers.WWWAuthenticate = "Bearer";
            }

            if (refusal.Allow is { } methods)
            {
                context.Response.Headers.Allow = methods;
            }

            if (refusal.RetryAfterSeconds is { } wait)
            {
                context.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
        }

        BrowserProtection.AddHeaders(context.Response, address is not null && refusal is null
            && BrowserProtection.IsPublic(address) && book.Reads?.Handles(address) != true && !AccountRoutes.Own(address)
            && !context.Request.Headers.ContainsKey("Cookie"));
        context.Response.Headers["X-Request-Number"] = number;
        ReadOnlyMemory<byte> bytes;
        if (refusal is null && proof.Attachment is { } attachment)
        {
            foreach (var (key, value) in attachment.Headers)
            {
                context.Response.Headers[key] = value;
            }

            bytes = attachment.Bytes;
        }
        else
        {
            bytes = Encoding.UTF8.GetBytes(text);
        }

        if (bytes.Length > 0 && (refusal is not null || proof.Attachment is null))
        {
            context.Response.ContentType = refusal is null ? "application/json; charset=utf-8" : "application/problem+json; charset=utf-8";
        }

        if (context.Response.StatusCode is not (204 or 304))
        {
            context.Response.ContentLength = bytes.Length;
        }

        if (bytes.Length > 0 && context.Request.Method != "HEAD")
        {
            await context.Response.Body.WriteAsync(bytes, context.RequestAborted).ConfigureAwait(false);
        }

        return (refusal, detail);
    }

    private (Refusal? Refusal, string Clean, string Detail) JudgeReply(Reply reply, SiteAddress address)
    {
        IReadOnlyList<Field> fields = address.Gives;
        int status = reply.Status;
        if (status is < 200 or > 499 or 206 or 226 or 301 or 302 or 303 or 305 or 306 or 307 or 308
            || ReasonPhrases.GetReasonPhrase(status).Length == 0
            || (status is 204 or 205 or 304 && fields.Count > 0))
        {
            return (FailedAnswer(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"the program answered with status {status}")), "", "");
        }

        if (status >= 400)
        {
            return (new Refusal(status, "The request could not be completed.", Events.WrongData, "the program refused the request"), "", "");
        }

        if (Encoding.UTF8.GetByteCount(reply.Body) > settings.AnswerBytes)
        {
            return (FailedAnswer("the answer is too large"), "", "");
        }

        if (reply.Action is { } name && book.Reads?.IsList(address, name) == true)
        {
            return (null, reply.Body, "");
        }

        (string clean, bool right, string detail) = DataCheck.CheckGiven(reply.Body, fields);
        if (!right)
        {
            return (FailedAnswer(detail), "", "");
        }

        return Encoding.UTF8.GetByteCount(clean) <= settings.AnswerBytes
            ? (null, clean, detail) : (FailedAnswer("the answer is too large"), "", "");
    }

    private static Refusal FailedAnswer(string detail) => new(500, "Something went wrong.", Events.ProgramFailed, detail);
}
