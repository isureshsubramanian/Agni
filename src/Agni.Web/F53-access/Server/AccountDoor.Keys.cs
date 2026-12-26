using System.Text.Json;

namespace Agni.Web.Access;

internal sealed partial class AccountDoor
{
    private async Task<WebAnswer> KeysAsync(AccountCall call)
    {
        string after = After(call, "key number") ?? string.Empty;
        if (after.Length > 0 && !Guid.TryParseExact(after, "N", out _))
        {
            throw AccountBody.Wrong("after", "must be one key number");
        }

        IReadOnlyList<ProgramKeyEntry> keys = await _login.ListKeysAsync(after.ToLowerInvariant(), PageSize, call.Token).ConfigureAwait(false);
        return AccountJson.Answer(200, json =>
        {
            json.WriteStartArray("keys");
            foreach (ProgramKeyEntry key in keys)
            {
                json.WriteStartObject();
                Key(json, key);
                json.WriteEndObject();
            }

            json.WriteEndArray();
            json.WriteString("next", keys.Count == PageSize ? keys[^1].Number : null);
        });
    }

    private async Task<WebAnswer> MakeKeyAsync(AccountCall call)
    {
        long person = call.Body.Number("person");
        string name = call.Body.Text("name");
        string[] rights = call.Body.Text("rights").Split(',', StringSplitOptions.TrimEntries);
        long days = call.Body.Number("days");
        if (rights.FirstOrDefault(right => !_rights.Contains(right, StringComparer.Ordinal)) is not null)
        {
            throw AccountBody.Wrong("rights", _rights.Count == 0
                ? "cannot be given: no route of this program takes a key"
                : "must be one or more of " + string.Join(", ", _rights) + ", with commas between them");
        }

        if (days > AccessLogin.LongestKeyDays)
        {
            throw AccountBody.Wrong("days", "must be at most " + AccountRefusals.Number(AccessLogin.LongestKeyDays));
        }

        MadeKey made = await _login.MakeKeyAsync(person, name, rights, (int)days, call.Token).ConfigureAwait(false);
        return made switch
        {
            { Change: KeyChange.Done, Key: { } key, Secret: { } secret } => AccountJson.Answer(201, json =>
            {
                Key(json, key);
                json.WriteString("key", secret);
            }),
            { Change: KeyChange.NoPerson } => throw AccountRefusals.NoPerson(),
            { Change: KeyChange.TooMany } => throw AccountRefusals.TooManyKeys(),
            _ => throw AccountBody.Wrong("name", "must have 1 to " + AccountRefusals.Number(AccessLogin.LongestKeyName) + " letters on one line"),
        };
    }

    private async Task<WebAnswer> CancelKeyAsync(AccountCall call)
    {
        if (!Guid.TryParseExact(call.Body.Text("number"), "N", out Guid id))
        {
            throw AccountBody.Wrong("number", "must be a key number from /account/keys");
        }

        return await _login.CancelKeyAsync(id, call.Token).ConfigureAwait(false) ? new WebAnswer(204) : throw AccountRefusals.NoKey();
    }

    private static void Key(Utf8JsonWriter json, ProgramKeyEntry key)
    {
        json.WriteString("number", key.Number);
        json.WriteString("name", key.Name);
        json.WriteNumber("person", key.Person);
        AccountJson.Texts(json, "rights", key.Rights);
        json.WriteString("made", key.Created.UtcDateTime);
        json.WriteString("ends", key.Expires.UtcDateTime);
    }
}
