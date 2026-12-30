using System.Data.Common;
using System.Security.Cryptography;
using System.Text.Json;
using AgniWeb.Front;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Data.Checks;

public sealed record ReviewStep(string Step, string? Handle = null, JsonElement? Options = null, string? Description = null, string? Change = null)
{
    public override string ToString() => nameof(ReviewStep);
}

public partial class ChangeReview
{
    public async Task<ReviewStep?> StartAsync(HttpContext context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Current || confirmed is not null || !passkeys.IsSite(context)
            || brake.Begin(context) is not { } browser || brake.DelaySeconds(browser) != 0)
        {
            return null;
        }

        return await AskAsync(context, "view", 0, browser, null, null, cancellationToken).ConfigureAwait(false);
    }

    private async Task<ReviewStep?> AskAsync(HttpContext context, string step, long person, SignInBrake.Browser browser,
        StoredPasskey? previous, StoredPasskey? updated, CancellationToken cancellationToken)
    {
        PasskeyOptions next = await passkeys.BeginSignInAsync(context, cancellationToken).ConfigureAwait(false);
        if (!Current || confirmed is not null || questions.Issue(new(step, next.State, person, null, previous,
            Confirmation: updated, Browser: browser)) is not { } handle)
        {
            return null;
        }

        string? text = step == "approve" ? FormattableString.Invariant(
            $"Application {policy.Application:N}\nPeople required for this change: {rule.PeopleRequired}\n{description}") : null;
        return new(step, handle, JsonElement.Parse(next.OptionsJson), text, text is null ? null : rule.Change);
    }

    public async Task<ReviewStep?> FinishAsync(HttpContext context, string step, string handle, string credentialJson,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (step is not ("view" or "view-second" or "approve" or "approve-second")
            || !Current || confirmed is not null || !passkeys.IsSite(context) || brake.Get(context) is not { } browser
            || brake.DelaySeconds(browser) != 0 || questions.Take(handle, step) is not { } question
            || !ReferenceEquals(question.Browser, browser))
        {
            return null;
        }

        try
        {
            ReviewStep? result = await VerifyAsync(context, question, credentialJson, browser, cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                brake.Fail(browser);
            }
            else
            {
                brake.Success(browser);
            }

            return result;
        }
        catch (Exception problem) when (problem is JsonException or CryptographicException or InvalidOperationException
            or ArgumentException or DbException or IOException or InvalidDataException or TimeoutException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            brake.Fail(browser);
            return null;
        }
    }

    private async Task<ReviewStep?> VerifyAsync(HttpContext context, QuestionState question, string json,
        SignInBrake.Browser browser, CancellationToken cancellationToken)
    {
        if (Passkeys.CredentialId(json) is not { } id)
        {
            return null;
        }

        AccountResult lookup = await accounts.DispatchAsync(new(AccountOperation.Credential) { Credential = id },
            cancellationToken).ConfigureAwait(false);
        bool second = question.Purpose is "view-second" or "approve-second";
        if (!lookup.Success || lookup.Key is not { } key || key.Person != lookup.Person || !rule.Reviewers.Contains(key.Person)
            || question.Person != 0 && key.Person != question.Person
            || second && (!lookup.NeedsTwo || question.Proof is null || question.Proof.CredentialId == id)
            || await passkeys.CompleteSignInAsync(context, key, question.State, json, cancellationToken).ConfigureAwait(false) is not { } proof)
        {
            return null;
        }

        if (!second && lookup.NeedsTwo)
        {
            return await AskAsync(context, question.Purpose + "-second", key.Person, browser, key, proof, cancellationToken).ConfigureAwait(false);
        }

        AccountCall call = new(AccountOperation.SignIn)
        {
            Previous = key,
            Verified = proof,
            PartnerPrevious = question.Proof,
            Partner = question.Confirmation,
        };
        if (!Current || !await accounts.ConfirmApprovalAsync(call, cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (question.Purpose is "view" or "view-second")
        {
            return await AskAsync(context, "approve", key.Person, browser, null, null, cancellationToken).ConfigureAwait(false);
        }

        return await AcceptAsync(new(key.Person, id, question.Proof?.CredentialId), cancellationToken).ConfigureAwait(false)
            ? new(confirmed is null ? "recorded" : "complete") : null;
    }
}
