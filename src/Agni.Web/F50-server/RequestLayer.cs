using System.Data.Common;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Agni.Runtime;
using Agni.Web.Access;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Agni.Web;

internal sealed class RequestLayer
{
    public const int CountedVisitors = 100_000;

    private readonly WebServerSettings _settings;
    private readonly Func<long, WebCall, Task> _answer;
    private readonly RouteFinder _routes;
    private readonly Dictionary<string, StaticFile> _files;
    private readonly TimeProvider _clock;
    private readonly VisitorHolds _holds = new();
    private readonly IRequestLog _log;
    private readonly RefusedLog _refused;
    private readonly UploadRemover _uploads;
    private readonly Access.AccountDoor? _door;
    private int _running;

    public RequestLayer(IReadOnlyList<WebRoute> routes, Func<long, WebCall, Task> answer, WebServerSettings settings, IRequestLog log, RefusedLog refused, UploadRemover uploads, Access.AccountDoor? door = null)
    {
        _settings = settings;
        _answer = answer;
        _door = door;
        _routes = new RouteFinder(door is null ? routes : [.. routes, .. door.Routes]);
        _files = settings.Files.ToDictionary(static file => file.Address, StringComparer.Ordinal);
        _clock = settings.Clock;
        Anonymous = new MinuteCounter(CountedVisitors, _clock);
        People = new MinuteCounter(CountedVisitors, _clock);
        _log = log;
        _refused = refused;
        _uploads = uploads;
    }

    public MinuteCounter Anonymous { get; }

    public MinuteCounter People { get; }

    public int Running => Volatile.Read(ref _running);

    public int Holding => _holds.Size;

    private IWhoIsAsking Who => _door?.Who ?? _settings.WhoIsAsking;

    public async Task HandleAsync(HttpContext context)
    {
        var state = new RequestState(Convert.ToHexString(RandomNumberGenerator.GetBytes(8)), _clock.GetTimestamp());
        context.Features.Set(LoggedRequest.Instance);
        try
        {
            await RunStepsAsync(context, state).ConfigureAwait(false);
        }
        finally
        {
            Finish(state);
            Log(context, state);
        }
    }

    private async Task RunStepsAsync(HttpContext context, RequestState state)
    {
        RequestAddress? address = null;
        try
        {
            await LimitsAsync(context, state).ConfigureAwait(false);
            HostName(context);
            address = AddressReader.Read(context.Features.Get<IHttpRequestFeature>()?.RawTarget ?? string.Empty);
            RouteMatch match = Route(context, state, address);
            if (state.Answer is null)
            {
                await AccessAsync(state, context.RequestAborted).ConfigureAwait(false);
                CrossSite(state);
                if (_door is { } door && state.Route is { } own && door.Owns(own))
                {
                    state.Answer = await door.AnswerAsync(own, context, state.Asker.Person, state.SessionUse == SessionUse.Allowed, state.Address, state.Time!.Token).ConfigureAwait(false);
                }
                else
                {
                    if (state.Asker.Person is { Ended.CanBeCanceled: true } person)
                    {
                        state.Time?.EndWith(person.Ended);
                    }

                    object?[] inputs = await InputAsync(context, state, match, address).ConfigureAwait(false);
                    if (state.Asker.Key is not null && context.Request.Method is not ("GET" or "HEAD") && (await AskerReader.FindAsync(context.Request, Who, state.Time!.Token).ConfigureAwait(false)).Key is null)
                    {
                        throw AccessCheck.NoLogin();
                    }

                    await HandlerAsync(state, inputs).ConfigureAwait(false);
                }
            }
        }
        catch (Exception problem)
        {
            Fail(context, state, problem);
        }

        if (state.VisitorLeft)
        {
            return;
        }

        Headers(context, state);
        await WriteAsync(context, state).ConfigureAwait(false);
    }

    private async Task LimitsAsync(HttpContext context, RequestState state)
    {
        state.Counted = true;
        if (Interlocked.Increment(ref _running) > _settings.AtOnce)
        {
            throw new WebFailureException(503, "busy", "The service is busy") { RetryAfter = 1 };
        }

        IHeaderDictionary headers = context.Request.Headers;
        bool chunked = headers.TransferEncoding.Count == 1 && string.Equals(headers.TransferEncoding[0], "chunked", StringComparison.OrdinalIgnoreCase);
        bool both = headers.TransferEncoding.Count > 0 && (headers.ContentLength is not null || headers.ContainsKey("X-Content-Length"));
        bool old = headers.TransferEncoding.Count > 0 && HttpProtocol.IsHttp10(context.Request.Protocol);
        if (both || old || (headers.TransferEncoding.Count > 0 && !chunked))
        {
            throw new WebFailureException(400, "bad-request", "The request is not clear") { CloseConnection = true };
        }

        state.Address = VisitorAddress.Of(context, _settings.Proxies);
        state.Asker = headers.Authorization.Count == 0
            ? await AskerReader.FindAsync(context.Request, Who, context.RequestAborted).ConfigureAwait(false)
            : await FindKeyAsync(context, "l:" + VisitorAddress.Network48(state.Address)).ConfigureAwait(false);
        state.SessionUse = CrossSiteCheck.Judge(context.Request, _settings.SiteNames, _settings.OtherSites);
        state.CountedAsker = state.SessionUse is SessionUse.Allowed or SessionUse.Opened ? state.Asker : state.Asker with { Person = null };
        state.Holder = VisitorName(state, VisitorAddress.Network48(state.Address));
        if (!_holds.Take(state.Holder, _settings.PerVisitor))
        {
            throw TooManyAtOnce();
        }
    }

    private async Task<Asker> FindKeyAsync(HttpContext context, string looking)
    {
        try
        {
            return _holds.Take(looking, _settings.PerVisitor)
                ? await AskerReader.FindAsync(context.Request, Who, context.RequestAborted).ConfigureAwait(false)
                : throw TooManyAtOnce();
        }
        finally
        {
            _holds.Release(looking);
        }
    }

    private static WebFailureException TooManyAtOnce() => new(429, "too-many", "Too many requests at once") { RetryAfter = 1 };

    private void HostName(HttpContext context)
    {
        if (!_settings.SiteNames.Contains(context.Request.Host.Host, StringComparer.OrdinalIgnoreCase) && !(_settings.ListenedAddressIsName && IsListenedAddress(context)))
        {
            throw new WebFailureException(400, "wrong-site", "This site name is not served here");
        }

        IPAddress connected = VisitorAddress.Connected(context);
        if (!context.Request.IsHttps && !IPAddress.IsLoopback(connected) && !VisitorAddress.IsProxy(connected, _settings.Proxies))
        {
            throw new WebFailureException(400, "needs-https", "Please use https");
        }
    }

    private static bool IsListenedAddress(HttpContext context)
    {
        HostString host = context.Request.Host;
        return context.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local)
            && (host.Port ?? (context.Request.IsHttps ? 443 : 80)) == context.Connection.LocalPort
            && string.Equals(host.Host, local.AddressFamily == AddressFamily.InterNetworkV6 ? "[" + local + "]" : local.ToString(), StringComparison.Ordinal);
    }

    private RouteMatch Route(HttpContext context, RequestState state, RequestAddress address)
    {
        string method = context.Request.Method;
        bool reading = method is "GET" or "HEAD";
        StaticFile? file = reading && _files.TryGetValue(address.Path, out StaticFile? known) ? known : null;
        RouteMatch match = _routes.Find(address.RawPath, method);
        if (file is null)
        {
            if (match.Allowed.Count == 0)
            {
                throw new WebFailureException(404, "not-found", "There is nothing at this address");
            }

            state.Allowed = match.Allowed;
            if (string.Equals(method, "OPTIONS", StringComparison.Ordinal))
            {
                context.Response.Headers.Allow = string.Join(", ", match.Allowed);
                state.Answer = new WebAnswer(204);
                return match;
            }

            if (match.Route is null)
            {
                context.Response.Headers.Allow = string.Join(", ", match.Allowed);
                throw new WebFailureException(405, "wrong-method", "This address does not take this method");
            }
        }

        state.File = file;
        state.Route = file is null ? match.Route : null;
        state.Limits = state.Route?.Limits ?? _settings.Limits;
        CountMinute(state);
        StartTime(context, state);
        return match;
    }

    private void CountMinute(RequestState state)
    {
        bool anonymous = state.CountedAsker is { Person: null, Key: null };
        string ownCount = "|" + (state.Route?.Limits is null ? string.Empty : state.Route.Name);
        string visitor = VisitorName(state, VisitorAddress.Network64(state.Address)) + ownCount;
        int perMinute = state.Limits.PerMinute;
        if (anonymous && VisitorAddress.IsVersion6(state.Address) && !Anonymous.IsFull(visitor, perMinute)
            && !Anonymous.Take("w:" + VisitorAddress.Network48(state.Address) + ownCount, perMinute * 10, out int wideWait))
        {
            throw new WebFailureException(429, "too-many", "Too many requests") { RetryAfter = wideWait };
        }

        MinuteCounter counter = anonymous ? Anonymous : People;
        if (!counter.Take(visitor, perMinute, out int wait))
        {
            throw new WebFailureException(429, "too-many", "Too many requests") { RetryAfter = wait };
        }
    }

    private static string VisitorName(RequestState state, string network) => state.CountedAsker switch
    {
        { Person: { } person } when state.SessionUse == SessionUse.Opened => "o:" + person.User,
        { Person: { } person } => "u:" + person.User,
        { Key: { } key } => "k:" + key.Owner,
        _ => "a:" + network,
    };

    private void StartTime(HttpContext context, RequestState state)
    {
        state.Time = new RequestTime(_clock, context.RequestAborted);
        if (state.File is null)
        {
            state.Time.EndAfter(TimeSpan.FromSeconds(state.Limits.Seconds));
        }
    }

    private async Task AccessAsync(RequestState state, CancellationToken cancellationToken)
    {
        WebRoute? asked = state.Route ?? (state.File?.Access is { } rule ? new WebRoute(0, "GET", state.File.Address, rule) : null);
        if (asked is null)
        {
            return;
        }

        if (state.Asker is { KeyGiven: true, Key: null } && !asked.Access!.Public
            && await Who.CountWrongKeyAsync(state.Address, cancellationToken).ConfigureAwait(false) is { Ticks: > 0 } wait)
        {
            throw new WebFailureException(429, "too-many", "Too many tries") { RetryAfter = AccountRefusals.Seconds(wait) };
        }

        state.UsesPerson = AccessCheck.Check(asked, state.Asker, _clock.GetUtcNow());
    }

    private static void CrossSite(RequestState state)
    {
        AccessRule? rule = state.Route?.Access ?? state.File?.Access;
        if (state.Asker.Key is not null && rule is { Public: false, Keys: not null })
        {
            return;
        }

        if (state.SessionUse == SessionUse.Refused)
        {
            throw CrossSiteCheck.Refused();
        }

        if (state.SessionUse == SessionUse.Dropped)
        {
            state.Asker = state.Asker with { Person = null };
            if (state.UsesPerson)
            {
                throw AccessCheck.NoLogin();
            }
        }
    }

    private async Task<object?[]> InputAsync(HttpContext context, RequestState state, RouteMatch match, RequestAddress address)
    {
        if (state.Route is null)
        {
            BodyReader.RefuseBody(context.Request);
            return [];
        }

        WebRoute route = state.Route;
        if (route.Parts is { } parts)
        {
            return await parts.ReadAsync(route, match, address, context, state.Limits, () => state.UploadedFile = UploadRemover.NewPath(_settings.UploadFolder), state.Asker.Person, state.Asker.Key, state.Time!.Token).ConfigureAwait(false);
        }

        object?[] inputs = InputReader.Read(route, match, address, context.Request.Headers);
        int bodyAt = InputReader.BodyIndex(route);
        ValueShape? shape = bodyAt < 0 ? null : route.AllInputs[bodyAt].Shape;
        object? body = await BodyReader.ReadAsync(route, shape, context, state.Limits, () => state.UploadedFile = UploadRemover.NewPath(_settings.UploadFolder), state.Time!.Token).ConfigureAwait(false);
        if (bodyAt >= 0)
        {
            inputs[bodyAt] = body;
        }

        return inputs;
    }

    private async Task HandlerAsync(RequestState state, object?[] inputs)
    {
        if (state.Route is null)
        {
            return;
        }

        WebRoute route = state.Route;
        CancellationToken stopping = state.Time!.Token;
        stopping.ThrowIfCancellationRequested();
        var call = new WebRequestCall(route, inputs, state.Asker.Person, state.Asker.Key, stopping);
        ProgramLog.Enter(state.Number, route.Method + " " + route.PathTemplate, _settings.Log is WebLogLines lines ? lines.Program : null);
        RequestTime time = state.Time;
        state.Work = Task.Run(() => ContainedWork.Run(() => _answer(route.Number, call), time.Token, time.VisitorLeft), CancellationToken.None);
        ContainedResult done = await state.Work.WaitAsync(stopping).ConfigureAwait(false);
        switch (done.Ending)
        {
            case ContainedEnding.CheckFailed:
                throw new WebFailureException(500, "stopped", "Something went wrong", new InvalidOperationException(done.Stop?.Message));
            case ContainedEnding.TimeUp or ContainedEnding.VisitorLeft when time.Revoked:
                throw AccessCheck.NoLogin();
            case ContainedEnding.TimeUp or ContainedEnding.VisitorLeft when time.IsOver:
                throw new WebFailureException(503, "too-slow", "The request took too long");
            case ContainedEnding.TimeUp or ContainedEnding.VisitorLeft:
                throw new OperationCanceledException(time.VisitorLeft);
            default:
                break;
        }

        state.Answer = route.Parts is { } parts ? parts.Answer(route, call) : AnswerShape.From(call);
    }

    private void Headers(HttpContext context, RequestState state)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        SafeHeaders.Add(context.Response.Headers);
        if (state.Failure is null)
        {
            bool asked = string.Equals(context.Request.Method, "OPTIONS", StringComparison.Ordinal);
            SafeHeaders.AddSharing(context, _settings.OtherSites, asked ? state.Allowed : []);
        }
    }

    private async Task WriteAsync(HttpContext context, RequestState state)
    {
        bool head = HttpMethods.IsHead(context.Request.Method);
        try
        {
            if (state.Failure is null && state.File is not null)
            {
                await AnswerWriter.WriteFileAsync(context, state.File, head, state.Time!, _clock).ConfigureAwait(false);
                return;
            }

            if (state.Failure is null && state.Answer is not null)
            {
                await AnswerWriter.WriteAsync(context, state.Answer, head, state.Time?.Token ?? context.RequestAborted).ConfigureAwait(false);
                return;
            }
        }
        catch (Exception problem)
        {
            Fail(context, state, problem);
            if (state.VisitorLeft)
            {
                return;
            }

            if (!context.Response.HasStarted)
            {
                context.Response.Clear();
                SafeHeaders.Add(context.Response.Headers);
            }
        }

        await AnswerWriter.WriteProblemAsync(context, state.Failure ?? new WebFailureException(), state.Number).ConfigureAwait(false);
    }

    private static void Fail(HttpContext context, RequestState state, Exception problem)
    {
        bool timeOver = state.Time is { IsOver: true };
        if (problem is OperationCanceledException && !timeOver && context.RequestAborted.IsCancellationRequested)
        {
            state.VisitorLeft = true;
            state.Reason = "visitor left";
            return;
        }

        WebFailureException failure = problem switch
        {
            WebFailureException known => known,
            OperationCanceledException when state.Time is { Revoked: true } => AccessCheck.NoLogin(),
            OperationCanceledException when timeOver => new WebFailureException(503, "too-slow", "The request took too long"),
            BadHttpRequestException { StatusCode: 413 } => new WebFailureException(413, "too-large", "The request is too large"),
            BadHttpRequestException bad => new WebFailureException(bad.StatusCode, "bad-request", "The request is not clear") { CloseConnection = true },
            DbException or AccessStorageException => new WebFailureException(503, "busy", "The service is busy") { RetryAfter = 2 },
            _ => new WebFailureException(500, "unexpected", "Something went wrong"),
        };
        state.Failure = failure;
        state.Reason = failure.Kind;
        state.Detail = problem switch
        {
            WebFailureException => problem.InnerException?.Message ?? string.Empty,
            OperationCanceledException when state.Time is { Revoked: true } => string.Empty,
            _ => problem.Message,
        };
    }

    private void Finish(RequestState state)
    {
        if (state.Work is { IsCompleted: false } work)
        {
            work.ContinueWith(
                done =>
                {
                    _ = done.Exception;
                    Release(state);
                },
                CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
            return;
        }

        Release(state);
    }

    private void Release(RequestState state)
    {
        state.Time?.Dispose();
        if (state.Holder is not null)
        {
            _holds.Release(state.Holder);
        }

        if (state.Counted)
        {
            Interlocked.Decrement(ref _running);
        }

        if (state.UploadedFile is not null)
        {
            FileRoutes.Forget(state.UploadedFile);
            _uploads.Remove(state.UploadedFile, state.Number);
        }
    }

    private void Log(HttpContext context, RequestState state)
    {
        int status = state.VisitorLeft ? 499 : context.Response.StatusCode;
        bool refused = status is 401 or 403 or 429 || state.Reason is "cross-site" or "wrong-site";
        string? route = state.Route is null ? null : state.Route.Method + " " + state.Route.PathTemplate;
        if (!_refused.ShouldWrite(refused, state.Reason + " " + route))
        {
            return;
        }

        _log.Write(new RequestLogLine(
            _clock.GetUtcNow(),
            refused ? "refused" : "request",
            route,
            status,
            _clock.GetElapsedTime(state.Began).TotalMilliseconds,
            state.Number,
            state.Asker.User,
            state.Reason,
            state.Detail));
    }
}
