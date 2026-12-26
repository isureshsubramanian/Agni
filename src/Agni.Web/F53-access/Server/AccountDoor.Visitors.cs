using System.Collections.Immutable;
using System.Text.Json;

namespace Agni.Web.Access;

internal sealed partial class AccountDoor
{
    private static Task<WebAnswer> PuzzleScriptAsync(AccountCall call) =>
        Task.FromResult(new WebAnswer(200, Text: PuzzleScript.Text, TextType: PuzzleScript.ContentType));

    private async Task<WebAnswer> SignInAsync(AccountCall call)
    {
        string email = call.Body.Text("email");
        string password = call.Body.Text("password");
        var extras = new SignInExtras(AccessCookies.Read(call.Cookies, AccessCookies.KnownBrowserName), call.Body.Maybe("puzzle"), call.Body.Maybe("solution"));
        AccessResult result = await _login.CheckPasswordAsync(email, password, call.Visitor, extras, call.Token).ConfigureAwait(false);
        if (result is not { Status: AccessStatus.Accepted, Value: { } step })
        {
            throw result.Status == AccessStatus.InvalidInput ? AccountRefusals.SignInRefused() : AccountRefusals.Of(result, AccountRefusals.SignInRefused);
        }

        call.Context.Response.Cookies.Append(AccessCookies.ChallengeName, step, AccessCookies.ChallengeOptions());
        return AccountJson.Word(200, "next", "code");
    }

    private async Task<WebAnswer> SignInCodeAsync(AccountCall call)
    {
        string code = call.Body.Text("code");
        AccessResult result = await _login.CompleteSignInAsync(call.Cookies, code, call.Token).ConfigureAwait(false);
        if (result is not { Status: AccessStatus.Accepted, Value: { } session })
        {
            throw AccountRefusals.Of(result, AccountRefusals.SignInRefused, "code");
        }

        SetSession(call, session);
        if (result.KnownBrowser is { } known)
        {
            call.Context.Response.Cookies.Append(AccessCookies.KnownBrowserName, known, AccessCookies.KnownBrowserOptions());
        }

        return AccountJson.Word(200, "next", "done");
    }

    private async Task<WebAnswer> SignOutAsync(AccountCall call)
    {
        await _login.SignOutAsync(call.Session, call.Token).ConfigureAwait(false);
        EndSession(call);
        return new WebAnswer(204);
    }

    private async Task<WebAnswer> SignOutEverywhereAsync(AccountCall call)
    {
        await _login.SignOutEverywhereAsync(call.Session, call.Token).ConfigureAwait(false);
        EndSession(call);
        return new WebAnswer(204);
    }

    private Task<WebAnswer> MeAsync(AccountCall call)
    {
        PersonSession person = call.SignedIn;
        return Task.FromResult(new WebAnswer(200, JsonText: AccountJson.User(person.Number ?? 0, person.Email ?? string.Empty, person.Roles)));
    }

    private async Task<WebAnswer> PasswordAsync(AccountCall call)
    {
        string password = call.Body.Text("password");
        string fresh = call.Body.Text("new_password");
        if (!_login.IsGoodPassword(fresh))
        {
            throw AccountRefusals.WeakPassword("new_password");
        }

        AccessResult result = await _login.ChangePasswordAsync(call.Session, password, fresh, call.Visitor, call.Token).ConfigureAwait(false);
        return result.Status == AccessStatus.Accepted ? new WebAnswer(204) : throw AccountRefusals.Of(result, AccountRefusals.Refused);
    }

    private Task<WebAnswer> ResetStartAsync(AccountCall call)
    {
        _resets.Request(call.Body.Text("email"), call.Visitor);
        return Task.FromResult(AccountJson.Word(202, "sent", "if-known"));
    }

    private async Task<WebAnswer> ResetFinishAsync(AccountCall call)
    {
        string code = call.Body.Text("code");
        string password = call.Body.Text("password");
        if (!_login.IsGoodPassword(password))
        {
            throw AccountRefusals.WeakPassword("password");
        }

        AccessStatus status = await _login.FinishResetAsync(code, password, call.Token).ConfigureAwait(false);
        return status switch
        {
            AccessStatus.Accepted => new WebAnswer(204),
            AccessStatus.Busy => throw AccountRefusals.Of(new AccessResult(status, retryAfter: TimeSpan.FromSeconds(2)), AccountRefusals.CodeRefused),
            _ => throw AccountRefusals.CodeRefused(),
        };
    }

    private async Task<WebAnswer> PhoneStartAsync(AccountCall call)
    {
        AccessResult result = await _login.StartPhoneEnrollmentAsync(call.Session, call.Body.Text("password"), call.Body.Text("code"), call.Visitor, call.Token)
            .ConfigureAwait(false);
        return result is { Status: AccessStatus.Accepted, Value: { } secret }
            ? AccountJson.Word(200, "phone_secret", AccountJson.PhoneSecret(secret))
            : throw AccountRefusals.Of(result, AccountRefusals.Refused);
    }

    private async Task<WebAnswer> PhoneFinishAsync(AccountCall call)
    {
        AccessStatus status = await _login.ConfirmPhoneEnrollmentAsync(call.Session, call.Body.Text("code"), call.Token).ConfigureAwait(false);
        return status == AccessStatus.Accepted ? new WebAnswer(204) : throw AccountRefusals.CodeRefused();
    }

    private async Task<WebAnswer> RecoveryCodesAsync(AccountCall call)
    {
        AccessRecoveryCodes result = await _login.RenewRecoveryCodesAsync(call.Session, call.Body.Text("password"), call.Body.Text("code"), call.Visitor, call.Token)
            .ConfigureAwait(false);
        return result.Status == AccessStatus.Accepted
            ? AccountJson.Answer(200, json => AccountJson.Texts(json, "recovery_codes", result.Codes))
            : throw AccountRefusals.Of(new AccessResult(result.Status, retryAfter: result.RetryAfter), AccountRefusals.Refused);
    }

    private async Task<WebAnswer> AcceptAsync(AccountCall call)
    {
        string code = call.Body.Text("code");
        string password = call.Body.Text("password");
        if (!_login.IsGoodPassword(password))
        {
            throw AccountRefusals.WeakPassword("password");
        }

        AccountEnrollment? made = await _login.AcceptInvitationAsync(code, password, _accounts.Manager, call.Token).ConfigureAwait(false);
        return made is null ? throw AccountRefusals.CodeRefused() : Enrolled(made.PhoneSecret, made.RecoveryCodes);
    }

    private async Task<WebAnswer> PhoneRestartAsync(AccountCall call)
    {
        AccountEnrollment? made = await _login.FinishPhoneRestartAsync(call.Body.Text("code"), call.Body.Text("password"), call.Token).ConfigureAwait(false);
        return made is null ? throw AccountRefusals.CodeRefused() : Enrolled(made.PhoneSecret, made.RecoveryCodes);
    }

    private Task<WebAnswer> SignUpAsync(AccountCall call)
    {
        if (!_accounts.OpenSignUp)
        {
            throw AccountRefusals.NoSignUp();
        }

        string email = call.Body.Text("email");
        _work.PostSignUp(call.Visitor, token => InviteNowAsync(email, _login.SignUpAsync(email, InvitationValid, token), token));
        return Task.FromResult(AccountJson.Word(202, "sent", "if-new"));
    }

    private async Task<WebAnswer> ProveAgainAsync(AccountCall call)
    {
        AccessResult result = await _login.ProveAgainAsync(call.Session, call.Body.Text("password"), call.Body.Text("code"), call.Visitor, call.Token)
            .ConfigureAwait(false);
        if (result is not { Status: AccessStatus.Accepted, Value: { } session })
        {
            throw AccountRefusals.Of(result, AccountRefusals.Refused);
        }

        SetSession(call, session);
        return new WebAnswer(204);
    }

    private async Task InviteNowAsync(string email, ValueTask<Invitation?> asked, CancellationToken cancellationToken)
    {
        Invitation? invitation = await asked.ConfigureAwait(false);
        if (invitation is null || AccessLogin.AccountName(email) is not { } to)
        {
            return;
        }

        if (invitation.Code is { } code)
        {
            await _work.SendAsync(AccountMessageTexts.Invited(to, code, InvitationValid), cancellationToken).ConfigureAwait(false);
        }
        else if (invitation.Known)
        {
            await _work.SendAsync(AccountMessageTexts.AlreadyKnown(to), cancellationToken).ConfigureAwait(false);
        }
    }

    private static WebAnswer Enrolled(string secret, ImmutableArray<string> codes) => AccountJson.Answer(200, json =>
    {
        json.WriteString("phone_secret", AccountJson.PhoneSecret(secret));
        AccountJson.Texts(json, "recovery_codes", codes);
    });

    private static void Person(Utf8JsonWriter json, PersonListing person)
    {
        json.WriteStartObject();
        json.WriteNumber("id", person.Number);
        json.WriteString("email", person.Account);
        json.WriteBoolean("invited", person.Invited);
        json.WriteBoolean("closed", person.Closed);
        AccountJson.Texts(json, "roles", person.Roles);
        json.WriteEndObject();
    }
}
