using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AgniWeb.Front;

internal sealed class AccountRoutes
{
    internal const string Root = "/agni-account";
    private const string Session = "__Host-AgniSession";
    private const string Pending = "__Host-AgniQuestion";
    private static readonly SiteAddress[] Routes =
    [
        Page(Root), Page(Root + "/script"), Page(Root + "/style"),
        Post("status"), Post("enroll-options"), Post("enroll"), Post("options"), Post("sign-in"),
        Post("second"), Post("enroll-second"), Post("sign-out"), Post("fresh-options"), Post("fresh"), Post("add"), Post("end-all"), Post("end-other"),
    ];

    private readonly Passkeys passkeys;
    private readonly AccountPort service;
    private readonly IReadOnlyList<TestPerson> people;
    private readonly Dictionary<string, long>? numbers;
    private readonly SignInBrake brake = new(TimeProvider.System, 512);
    internal SessionWork Running { get; } = new(TimeProvider.System);
    private readonly Questions questions = new(TimeProvider.System, 512);

    internal AccountRoutes(AccountPort service, Site site, int port)
    {
        this.service = service;
        passkeys = new Passkeys(port);
        people = site.People;
        if (site.Declarations.ValueKind == JsonValueKind.Object)
        {
            numbers = site.Declarations.Deserialize(DeclarationJson.Default.Declarations)!.Actors
                .ToDictionary(static a => a.Name, static a => a.Number, StringComparer.Ordinal);
        }
    }

    private static SiteAddress Page(string path) => new("GET", path, SiteAddress.Everybody, [], [], 0);
    private static SiteAddress Post(string name) => new("POST", Root + "/" + name, SiteAddress.Everybody, [], [], 65536);
    internal static bool Reserved(SiteAddress address) => address.Path == Root || address.Path.StartsWith(Root + "/", StringComparison.Ordinal);
    internal static bool Own(SiteAddress? address) => address is not null && Array.Exists(Routes, item => ReferenceEquals(item, address));

    internal static bool IsSessionControl(SiteAddress address) => Own(address)
        && address.Path is Root + "/sign-out" or Root + "/end-all" or Root + "/end-other" or Root + "/status";

    internal static SiteAddress? Find(HttpContext context)
    {
        HttpRequest request = context.Request;
        if (context.Features.Get<IHttpRequestFeature>()?.RawTarget != request.Path.Value)
        {
            return null;
        }

        return Array.Find(Routes, item => item.Path == request.Path.Value && item.Method == request.Method);
    }

    internal static string ContentType(SiteAddress address) => address.Path switch
    {
        Root => "text/html; charset=utf-8",
        Root + "/script" => "text/javascript; charset=utf-8",
        Root + "/style" => "text/css; charset=utf-8",
        _ => "application/json; charset=utf-8",
    };

    private static string? Cookie(HttpContext context, string name)
    {
        CookieReadResult read = CookieReader.Read(context.Request);
        return read.Reason is null ? read.Cookies.GetValueOrDefault(name) : null;
    }

    private TestPerson? Known(AccountResult result) =>
        result.Success && result.Person > 0 && result.Name is not null
            && (numbers is null || numbers.GetValueOrDefault(result.Name) == result.Person)
            ? people.FirstOrDefault(person => person.Name == result.Name) : null;

    internal async Task<TestPerson?> ResolveAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!context.Request.IsHttps || Cookie(context, Session) is not { Length: 43 } token)
        {
            return null;
        }

        return Known(await service.AskAsync(new(AccountOperation.Find) { Token = token }, cancellationToken).ConfigureAwait(false));
    }

    internal static byte[] SessionFingerprint(HttpContext context) =>
        Cookie(context, Session) is { Length: 43 } token ? SHA256.HashData(Encoding.ASCII.GetBytes(token)) : throw new AccessEndedException();

    internal async Task<bool> ActiveAsync(byte[] fingerprint, TestPerson person, CancellationToken cancellationToken)
    {
        AccountResult result = await service.AskAsync(new(AccountOperation.CheckActive) { Fingerprint = fingerprint },
            cancellationToken).ConfigureAwait(false);
        return ReferenceEquals(person, Known(result));
    }

    private static Reply Pause(HttpContext context, int seconds)
    {
        context.Response.Headers.RetryAfter = seconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return new(429, """{"status":429,"message":"Wait before trying to sign in again."}""");
    }

    private Reply? Options(HttpContext context, PasskeyOptions options, QuestionState state)
    {
        if (questions.Issue(state) is not { } id)
        {
            return null;
        }

        CookieMaker.Set(context.Response, Pending, id, CookieSameSite.Strict, null, TimeProvider.System);
        return new(200, options.OptionsJson);
    }

    private static bool Empty(JsonElement body) => body.ValueKind == JsonValueKind.Object && !body.EnumerateObject().Any();

    internal async Task<Reply?> ServeAsync(HttpContext context, SiteAddress address, TestPerson? person,
        ReadOnlyMemory<byte> body, Func<TestPerson?, bool> permitted, CancellationToken cancellationToken)
    {
        if (!context.Request.IsHttps || !Own(address))
        {
            return null;
        }

        if (address.Method == "GET")
        {
            return new(200, address.Path switch
            {
                Root => AccountPage.Html,
                Root + "/script" => AccountPage.Script,
                _ => AccountPage.Styles,
            });
        }

        if (!passkeys.IsSite(context) || CookieReader.Read(context.Request).Reason is not null)
        {
            return null;
        }

        string operation = address.Path[(Root.Length + 1)..];
        string? token = Cookie(context, Session);
        QuestionState? question = null;
        if (operation is "enroll" or "enroll-second" or "sign-in" or "second" or "fresh" or "add")
        {
            question = questions.Take(Cookie(context, Pending), operation);
            CookieMaker.Delete(context.Response, Pending, CookieSameSite.Strict);
            if (question is null || (operation is "fresh" or "add"
                && (person is null || token is null || question.Session is null
                    || !CryptographicOperations.FixedTimeEquals(question.Session, SHA256.HashData(Encoding.ASCII.GetBytes(token))))))
            {
                return null;
            }
        }

        using JsonDocument document = JsonDocument.Parse(body, new JsonDocumentOptions { AllowDuplicateProperties = false, MaxDepth = 16 });
        JsonElement input = document.RootElement;
        if (input.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        switch (operation)
        {
            case "options" when Empty(input):
                if (brake.Begin(context) is not { } browser)
                {
                    return null;
                }

                int delay = brake.DelaySeconds(browser);
                if (delay > 0)
                {
                    return Pause(context, delay);
                }

                PasskeyOptions options = await passkeys.BeginSignInAsync(context, cancellationToken).ConfigureAwait(false);
                return Options(context, options, new("sign-in", options.State, 0, null, Browser: browser));
            case "enroll-options" when input.GetPropertyCount() == 1 && input.TryGetProperty("invitation", out var text)
                && text.ValueKind == JsonValueKind.String && text.GetString() is { Length: 43 } invitation:
                byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(invitation));
                AccountResult target = await service.AskAsync(new(AccountOperation.Invitation) { Invitation = digest }, cancellationToken).ConfigureAwait(false);
                if (Known(target) is not { } invited || !permitted(invited))
                {
                    return null;
                }

                PasskeyOptions register = await passkeys.BeginRegistrationAsync(context, target.Person, invited.Name, cancellationToken).ConfigureAwait(false);
                return Options(context, register, new("enroll", register.State, target.Person, digest,
                    SecondFor: target.NeedsTwo ? invited.Name : null));
            case "fresh-options" when person is not null && token is not null && input.GetPropertyCount() == 1 && input.TryGetProperty("device", out var device)
                && device.ValueKind == JsonValueKind.Number && device.TryGetInt64(out long number) && number >= 0:
                AccountResult current = await service.AskAsync(new(AccountOperation.Find) { Token = token }, cancellationToken).ConfigureAwait(false);
                if (current.NeedsTwo || !ReferenceEquals(Known(current), person))
                {
                    return null;
                }

                PasskeyOptions fresh = await passkeys.BeginSignInAsync(context, cancellationToken).ConfigureAwait(false);
                return Options(context, fresh, new("fresh", fresh.State, current.Person, null, Device: number,
                    Session: SHA256.HashData(Encoding.ASCII.GetBytes(token))));
            case "enroll" or "enroll-second" or "add" when question is not null:
                StoredPasskey? created = await passkeys.CompleteRegistrationAsync(context, question.Person, question.State,
                    input.GetRawText(), cancellationToken).ConfigureAwait(false);
                if (created is null || !permitted(person))
                {
                    return null;
                }

                if (operation == "enroll" && question.SecondFor is { } name)
                {
                    var second = await passkeys.BeginRegistrationAsync(context, question.Person, name, [created], cancellationToken).ConfigureAwait(false);
                    return Options(context, second, new("enroll-second", second.State, question.Person, question.Invitation, created));
                }

                AccountCall save = new(operation == "add" ? AccountOperation.AddDevice : AccountOperation.Enroll)
                {
                    Token = token, Invitation = question.Invitation, Verified = created, Confirmation = question.Confirmation,
                    Partner = operation == "enroll-second" ? question.Proof : null,
                    Previous = operation == "add" ? question.Proof : null,
                };
                return (await service.AskAsync(save, cancellationToken).ConfigureAwait(false)).Success ? new(204, "") : null;
            case "sign-in" or "second" or "fresh" when question is not null:
                return await ConfirmAsync(context, input.GetRawText(), question, person, permitted, cancellationToken).ConfigureAwait(false);
            case "end-other" when person is not null && input.GetPropertyCount() == 1 && input.TryGetProperty("selection", out var selected)
                && selected.ValueKind == JsonValueKind.String && selected.GetString() is { Length: 43 } selection:
                AccountResult other = await service.AskAsync(new(AccountOperation.EndOther)
                    { Token = token, Selection = selection }, cancellationToken).ConfigureAwait(false);
                if (!other.Success || other.Ended is not { Length: 32 } endedFingerprint)
                {
                    return null;
                }

                Running.End(person, endedFingerprint);
                return new(204, "");
            case "sign-out" or "end-all" when Empty(input):
                AccountResult ended = await service.AskAsync(new(operation == "end-all" ? AccountOperation.EndAll : AccountOperation.SignOut)
                    { Token = token }, cancellationToken).ConfigureAwait(false);
                if (person is not null && ended.Success)
                {
                    Running.End(person, operation == "end-all" ? null : SessionFingerprint(context));
                }

                CookieMaker.Delete(context.Response, Session, CookieSameSite.Strict);
                CookieMaker.Delete(context.Response, Pending, CookieSameSite.Strict);
                context.Response.Headers["Clear-Site-Data"] = "\"storage\", \"cache\"";
                return ended.Success || person is null ? new(204, "") : null;
            case "status" when Empty(input):
                if (person is null)
                {
                    return new(200, """{"signedIn":false,"devices":[],"sessions":[]}""");
                }

                var devices = await service.AskAsync(new(AccountOperation.Devices) { Token = token }, cancellationToken).ConfigureAwait(false);
                var sessions = await service.AskAsync(new(AccountOperation.Sessions) { Token = token }, cancellationToken).ConfigureAwait(false);
                return devices.Numbers is { } list && sessions.Sessions is { } times
                    ? new(200, "{\"signedIn\":true,\"protectedAccount\":" + (devices.NeedsTwo ? "true" : "false")
                        + ",\"devices\":" + JsonSerializer.Serialize(list, AccountJson.Default.Int64Array)
                        + ",\"sessions\":" + JsonSerializer.Serialize(times, AccountJson.Default.SessionViewArray) + "}") : null;
            default:
                return null;
        }
    }

    private async Task<Reply?> ConfirmAsync(HttpContext context, string json, QuestionState question, TestPerson? person,
        Func<TestPerson?, bool> permitted, CancellationToken cancellationToken)
    {
        SignInBrake.Browser? browser = question.Browser;
        if (question.Purpose != "fresh")
        {
            if (browser is null || !ReferenceEquals(browser, brake.Get(context)))
            {
                return null;
            }

            int seconds = brake.DelaySeconds(browser);
            if (seconds > 0)
            {
                return Pause(context, seconds);
            }
        }

        Reply? FailedProof()
        {
            int wait = browser is null ? 0 : brake.Fail(browser);
            return wait > 0 ? Pause(context, wait) : null;
        }

        if (Passkeys.CredentialId(json) is not { } id)
        {
            return FailedProof();
        }

        var lookup = await service.AskAsync(new(AccountOperation.Credential) { Credential = id }, cancellationToken).ConfigureAwait(false);
        if (Known(lookup) is not { } known || lookup.Key is not { } key || lookup.Person != key.Person || !permitted(known)
            || question.Purpose == "second" && (!lookup.NeedsTwo || key.Person != question.Person || question.Proof?.CredentialId == id)
            || question.Purpose == "fresh" && (lookup.NeedsTwo || key.Person != question.Person || !ReferenceEquals(known, person)))
        {
            return FailedProof();
        }

        StoredPasskey? updated = await passkeys.CompleteSignInAsync(context, key, question.State, json, cancellationToken).ConfigureAwait(false);
        if (updated is null)
        {
            return FailedProof();
        }

        if (!permitted(known))
        {
            return null;
        }

        if (question.Purpose == "sign-in" && lookup.NeedsTwo)
        {
            var second = await passkeys.BeginSignInAsync(context, cancellationToken).ConfigureAwait(false);
            return Options(context, second, new("second", second.State, key.Person, null, key, Confirmation: updated, Browser: browser));
        }

        if (question.Purpose == "fresh" && question.Device == 0)
        {
            var register = await passkeys.BeginRegistrationAsync(context, key.Person, known.Name, [key], cancellationToken).ConfigureAwait(false);
            return Options(context, register, new("add", register.State, key.Person, null, key,
                Confirmation: updated, Session: question.Session));
        }

        bool remove = question.Purpose == "fresh";
        string marker = "__Host-AgniKnown-" + Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes(key.Person.ToString(System.Globalization.CultureInfo.InvariantCulture))).AsSpan(0, 16));
        AccountCall call = new(remove ? AccountOperation.RemoveDevice : AccountOperation.SignIn)
        {
            Token = Cookie(context, Session), Previous = key, Verified = updated, Device = question.Device,
            Partner = question.Confirmation, PartnerPrevious = question.Proof,
            Browser = remove ? null : Cookie(context, marker),
        };
        var response = await service.AskAsync(call, cancellationToken).ConfigureAwait(false);
        if (!response.Success || response.Person != key.Person)
        {
            return null;
        }

        if (!remove)
        {
            if (response.Token is not { Length: 43 } token || response.Browser is not { Length: 43 } recognized || browser is null)
            {
                return null;
            }

            brake.Success(browser);
            CookieMaker.Set(context.Response, marker, recognized, CookieSameSite.Strict, TimeSpan.FromDays(30), TimeProvider.System);
            CookieMaker.Set(context.Response, Session, token, CookieSameSite.Strict, null, TimeProvider.System);
        }

        return new(204, "");
    }
}
