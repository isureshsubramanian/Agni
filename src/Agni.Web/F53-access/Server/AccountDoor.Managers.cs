using System.Globalization;
using Microsoft.AspNetCore.Http;

namespace Agni.Web.Access;

internal sealed partial class AccountDoor
{
    private async Task<WebAnswer> PeopleAsync(AccountCall call)
    {
        long after = 0;
        if (After(call, "whole number") is { } given && !long.TryParse(given, NumberStyles.None, CultureInfo.InvariantCulture, out after))
        {
            throw AccountBody.Wrong("after", "must be one whole number");
        }

        IReadOnlyList<PersonListing> people = await _login.ListPeopleAsync(after, PageSize, call.Token).ConfigureAwait(false);
        return AccountJson.Answer(200, json =>
        {
            json.WriteStartArray("people");
            foreach (PersonListing person in people)
            {
                Person(json, person);
            }

            json.WriteEndArray();
            if (people.Count == PageSize)
            {
                json.WriteNumber("next", people[^1].Number);
            }
            else
            {
                json.WriteNull("next");
            }
        });
    }

    private static string? After(AccountCall call, string kind)
    {
        string[] given = [.. call.Context.Request.Query["after"].Select(static value => value ?? string.Empty)];
        string[] other = [.. call.Context.Request.Query.Keys.Where(static key => key != "after")];
        if (other.Length > 0)
        {
            throw AccountBody.Wrong(other[0], "is not a field of this address");
        }

        return given.Length > 1 ? throw AccountBody.Wrong("after", "must be one " + kind) : given.FirstOrDefault();
    }

    private Task<WebAnswer> InviteAsync(AccountCall call)
    {
        string email = call.Body.Text("email");
        string[] roles = call.Body.Maybe("role") is null ? [] : [Role(call)];
        _work.Post(AccountRoom.Invitations, token => InviteNowAsync(email, _login.InviteAsync(email, roles, InvitationValid, token), token));
        return Task.FromResult(AccountJson.Word(202, "sent", "if-new"));
    }

    private async Task<WebAnswer> RoleAsync(AccountCall call, bool give)
    {
        long person = call.Body.Number("person");
        string role = Role(call);
        return Changed(await _login.ChangeRoleAsync(person, role, give, _accounts.Manager, call.Token).ConfigureAwait(false));
    }

    private async Task<WebAnswer> CloseAsync(AccountCall call, bool close)
    {
        long person = call.Body.Number("person");
        return Changed(await _login.CloseAsync(person, close, _accounts.Manager, call.Token).ConfigureAwait(false));
    }

    private async Task<WebAnswer> EndSessionsAsync(AccountCall call) =>
        Changed(await _login.EndSessionsAsync(call.Body.Number("person"), call.Token).ConfigureAwait(false));

    private async Task<WebAnswer> RestartPhoneAsync(AccountCall call)
    {
        long person = call.Body.Number("person");
        string? given = call.Body.Maybe("person_checked");
        if (given is not (null or "yes"))
        {
            throw AccountBody.Wrong("person_checked", "must be yes or left out");
        }

        PhoneRestart restart = await _login.RestartPhoneAsync(call.Session, _accounts.Manager, person, given is not null, call.Token).ConfigureAwait(false);
        if (restart is { Account: { } to, Code: { } code })
        {
            _work.Post(AccountRoom.Invitations, token => _work.SendAsync(AccountMessageTexts.PhoneCode(to, code), token));
        }

        return restart.Change == PeopleChange.SlowDown
            ? throw AccountRefusals.Of(new AccessResult(AccessStatus.SlowDown, retryAfter: restart.RetryAfter), AccountRefusals.Refused)
            : Changed(restart.Change);
    }

    private static WebAnswer Changed(PeopleChange change) => change switch
    {
        PeopleChange.Done => new WebAnswer(204),
        PeopleChange.LastManager => throw AccountRefusals.LastManager(),
        PeopleChange.OwnAccount => throw AccountRefusals.OwnAccount(),
        PeopleChange.NotManager => throw AccessCheck.NoLogin(),
        PeopleChange.PasswordByMail => throw AccountRefusals.PasswordByMail(),
        _ => throw AccountRefusals.NoPerson(),
    };
}
