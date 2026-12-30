using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using AgniWeb.Data.Checks;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class ProgramRows
{
    internal static async IAsyncEnumerable<(string Reason, bool Passed)> Registrations(ProgramSite site, ApprovedActions approved,
        CommandCatalog catalog, ApprovedActions visitorActions, CommandCatalog visitorCatalog, CommandCatalog? previous,
        HumanReview person, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        using ECDsa signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa replacement = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        PublicKey publicKey = new(signing);
        ProgramIdentity program = new(Guid.NewGuid());
        ProgramIdentity other = new(Guid.NewGuid());
        ProgramAction view = new(DeclarationRows.View.Name, "view");
        DateTimeOffset now = person.At;
        DateTimeOffset end = now.AddHours(1);
        yield return ("public access alone is not a program grant",
            ProgramPermissions.Propose(visitorActions, visitorCatalog, program, publicKey, end, [view]) is null);
        yield return ("catalog from another caller review",
            ProgramPermissions.Propose(approved, visitorCatalog, program, publicKey, end, [view]) is null);
        var ordinary = catalog.Operations["view"].Bind(null, static (_, _, _, _, _) =>
            throw new InvalidOperationException("Unverified program work reached the database."));
        foreach (var (actor, proof) in new (long?, string?)[] { (null, null), (41L, null), (null, "visitor") })
        {
            yield return ("visitor and guest paths stay closed in the data worker",
                await ordinary.Run(actor, 1, [12L, 1L], proof, cancellationToken) is null);
        }

        foreach (ProgramAction[] invalid in new ProgramAction[][]
        {
            [default], [view, view], [view with { Name = "*" }], [view with { Name = "View" }],
            [view with { Address = "POST /rename" }], [new("POST /rename", "rename")],
            [new("GET /preview/{id}", "preview")],
        })
        {
            yield return ("no invalid grant or substitute for human or guest proof",
                ProgramPermissions.Propose(approved, catalog, program, publicKey, end, invalid) is null);
        }

        ProgramPermissions Plan(ProgramIdentity caller, PublicKey material, DateTimeOffset until, params ProgramAction[] requested) =>
            ProgramPermissions.Propose(approved, catalog, caller, material, until, requested) ?? throw new InvalidDataException();
        ProgramAction[] requested = [view];
        ProgramPermissions limited = Plan(program, publicKey, end, requested);
        requested[0] = default;
        ProgramPermissions empty = Plan(program, publicKey, end);
        ProgramPermissions changed = Plan(program, new(replacement), end, view);
        yield return ("no program", ProgramPermissions.Propose(approved, catalog, default, publicKey, end, []) is null);
        yield return ("no end", ProgramPermissions.Propose(approved, catalog, program, publicKey, default, []) is null);
        yield return ("only public material retained", limited.PublicKeyInfo.SequenceEqual(signing.ExportSubjectPublicKeyInfo()));
        yield return ("equivalent expiry", limited.ReviewId == Plan(program, publicKey, end.ToOffset(TimeSpan.FromHours(1)), view).ReviewId);
        foreach (var revised in new[] { empty, changed, Plan(other, publicKey, end, view), Plan(program, publicKey, end.AddTicks(1), view) })
        {
            yield return ("changed registration needs a new review", revised.ReviewId != limited.ReviewId);
        }

        string stored = limited.Definition();
        var restored = ProgramPermissions.Restore(approved, catalog, program, stored, end);
        yield return ("rebuild public material and exact grants", restored is not null && restored.ReviewId == limited.ReviewId
            && restored.PublicKeyInfo.SequenceEqual(limited.PublicKeyInfo) && restored.Covers(view, catalog));
        foreach (string broken in new[]
        {
            "null", "{}", """{"PublicKey":"AA==","Actions":[]}""", stored + "[]",
            stored.Replace("\"Actions\"", "\"Actions\":[],\"Actions\"", StringComparison.Ordinal),
            stored.Replace("\"view\"", "\"other\"", StringComparison.Ordinal),
        })
        {
            yield return ("unreadable or unapproved stored rights",
                ProgramPermissions.Restore(approved, catalog, program, broken, end) is null);
        }

        var commands = ReviewedProgramOperator.ProposedCommands(catalog.Provider.ToString());
        ReviewedProgramOperator? Open(IReadOnlyDictionary<string, string> reviewed) =>
            ReviewedProgramOperator.Open(catalog.Provider.ToString(), reviewed, static (_, _) => throw new InvalidOperationException());
        ReviewedProgramOperator service = Open(commands) ?? throw new InvalidDataException();
        DateTimeOffset deadline = DateTimeOffset.UtcNow.AddDays(8);
        ProgramAction[] actions = [view];
        ProgramKeyRequest request = new(program.Value, publicKey, deadline, actions);
        ProgramKeyProposal details = await service.PrepareAsync(site, request, cancellationToken) ?? throw new InvalidDataException();
        actions[0] = default;
        yield return ("key review describes the original request", details.Description.Contains(program.Value.ToString("N"), StringComparison.Ordinal)
            && details.Description.Contains(limited.PublicKeyId, StringComparison.Ordinal)
            && details.Description.Contains(deadline.UtcDateTime.ToString("O", CultureInfo.InvariantCulture), StringComparison.Ordinal)
            && details.Description.Contains("view on entry", StringComparison.Ordinal)
            && details.Description.Contains("published to be true", StringComparison.Ordinal)
            && details.Description.Contains("Return label", StringComparison.Ordinal)
            && !details.Description.Contains("rename", StringComparison.Ordinal)
            && !details.Description.Contains("preview", StringComparison.Ordinal)
            && await service.PrepareAsync(site, request, cancellationToken) is null);
        ProgramKeyRequest blank = request with { Actions = [] };
        Guid application = Guid.NewGuid();
        long[] assigned = [22, 11];
        ApprovalRule two = new(ApplicationApprovalPolicy.ProgramKey, 2, assigned);
        ApprovalRule independentRule = new("other-change", 1, [11]);
        ApprovalRule[] rules = [two, independentRule];
        string policyId = ApplicationApprovalPolicy.ProposedReference(application, rules) ?? throw new InvalidDataException();
        ProgramApproval operatorReview = new("operator", DateTimeOffset.UtcNow, policyId);
        foreach (ApprovalRule[] wrong in new ApprovalRule[][]
        {
            [], [two, two], [two with { Change = "" }], [two with { PeopleRequired = 0 }],
            [two with { PeopleRequired = 3 }], [two with { Reviewers = [11] }], [two with { Reviewers = [22, 22] }],
            [two with { Reviewers = [0, 11] }], [two with { Reviewers = [11, -1] }],
        })
        {
            yield return ("invalid or incomplete approval policy", ApplicationApprovalPolicy.ProposedReference(application, wrong) is null);
        }

        foreach (ApprovalRule[] different in new ApprovalRule[][]
        {
            [two], [two with { PeopleRequired = 1 }, independentRule], [two with { Reviewers = [11, 33] }, independentRule],
        })
        {
            yield return ("operator must review changed rules", ApplicationApprovalPolicy.Open(application, different, operatorReview) is null);
        }

        var policy = ApplicationApprovalPolicy.Open(application, rules, operatorReview) ?? throw new InvalidDataException();
        assigned[0] = 77;
        yield return ("application and change must both match",
            policy.RuleFor(application, "program-key") is { PeopleRequired: 2 } selected && selected.Reviewers.SequenceEqual([11L, 22L])
            && policy.RuleFor(application, "other-change")?.PeopleRequired == 1 && policy.RuleFor(application, "absent") is null
            && policy.RuleFor(Guid.NewGuid(), "program-key") is null
            && ApplicationApprovalPolicy.Open(application, rules, operatorReview) is null
            && ApplicationApprovalPolicy.ProposedReference(application, [independentRule, two with { Reviewers = [11, 22] }]) == policyId);
        policy.Retire();
        yield return ("retired rules grant nothing", policy.RuleFor(application, "program-key") is null);
        yield return ("typed approval alone cannot issue a key",
            await service.IssueAsync(site, request with { Actions = [view] }, operatorReview with { For = details.Reference }, cancellationToken) is null);
        var noneGranted = await service.PrepareAsync(site, blank, cancellationToken);
        yield return ("no implied permission in the review", noneGranted is not null
            && noneGranted.Description.Contains("grants no actions", StringComparison.Ordinal)
            && !noneGranted.Description.Contains("view on entry", StringComparison.Ordinal));
        var validUntil = Plan(program, publicKey, deadline, view);
        HumanReview exact = person with { For = details.Reference, At = DateTimeOffset.UtcNow };
        await using var matching = ProgramRegistration.FromReview(validUntil, exact);
        await using var mismatch = ProgramRegistration.FromReview(Plan(program, publicKey, deadline), exact);
        yield return ("only the displayed actions match", matching is not null && mismatch is null);
        yield return ("unreviewed catalog cannot give a proposal",
            await service.PrepareAsync(site with { ReviewedContracts = [] }, blank, cancellationToken) is null);
        foreach (string name in commands.Keys)
        {
            Dictionary<string, string> altered = new(commands, StringComparer.OrdinalIgnoreCase);
            altered.Remove(name);
            yield return ("missing operator command", Open(altered) is null);
            altered.Add(name.ToUpperInvariant(), commands[name]);
            yield return ("case changed in reviewed command", Open(altered) is null);
            altered.Remove(name);
            altered.Add(name, commands[name] + " ");
            yield return ("changed operator command", Open(altered) is null);
        }

        await using ProgramRegistration registration = new(limited);
        HumanReview vote = person with { For = registration.ReviewId };
        await using var replay = ProgramRegistration.FromReview(limited, vote);
        yield return ("review preserves identity before issue", replay?.KeyId == registration.KeyId);
        await using var replaced = ProgramRegistration.FromReview(changed, vote);
        yield return ("a changed key invalidates saved approval", replaced is null);
        await using var reloaded = ProgramRegistration.Restore(limited, registration.KeyId, vote, catalog, now);
        yield return ("reload with exact review", reloaded?.Issued == now);
        foreach (string wrong in new[] { "", registration.KeyId.ToUpperInvariant(), registration.KeyId + " ", "agni_program_" + Guid.Empty.ToString("N") })
        {
            yield return ("invalid key reference", !ProgramRegistration.ValidId(wrong));
        }

        await using ProgramRegistration unprivileged = new(empty);
        string emptyId = unprivileged.Issue(vote with { For = unprivileged.ReviewId }, catalog, now) ?? throw new InvalidDataException();
        using var none = unprivileged.LinkWork(program, emptyId, empty.PublicKeyId, view, catalog, now, cancellationToken);
        yield return ("no default actions", none is null);
        foreach (HumanReview? invalid in new HumanReview?[] { null, person, vote with { At = now.AddTicks(1) }, vote with { Reviewer = "" } })
        {
            yield return ("exact current human approval required", registration.Issue(invalid, catalog, now) is null);
        }

        yield return ("same SQL under different rules", registration.Issue(vote, visitorCatalog, now) is null);
        yield return ("expired proposal", registration.Issue(vote, catalog, end) is null);
        if (previous is not null)
        {
            yield return ("another database command", registration.Issue(vote, previous, now) is null);
        }

        string id = registration.Issue(vote, catalog, now) ?? throw new InvalidDataException();
        await using ProgramRegistration independent = new(limited);
        yield return ("a review belongs to one registration", independent.Issue(vote, catalog, now) is null);
        string second = independent.Issue(vote with { For = independent.ReviewId }, catalog, now) ?? throw new InvalidDataException();
        yield return ("distinct key identifiers", id.StartsWith("agni_program_", StringComparison.Ordinal) && id != second);
        yield return ("issued once", registration.Issue(vote, catalog, now) is null);
        using ECDsa otherCurve = ECDsa.Create(ECCurve.NamedCurves.nistP384);
        yield return ("only P-256 signing keys", ProgramPermissions.Propose(approved, catalog, program, new(otherCurve), end, [view]) is null);
        const string origin = "https://localhost";
        const string path = "/entry/12";
        const string digest = "sha-256=:47DEQpj8HBSa+/TImW+5JCeuQeRkm5NMpJWZG3hSuFU=:";
        string parameters = "(\"@method\" \"@target-uri\" \"agni-action\" \"content-digest\");created="
            + now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
            + $";nonce=\"{Guid.NewGuid():N}\";keyid=\"{id}\";alg=\"ecdsa-p256-sha256\"";
        string basis = string.Join('\n', "\"@method\": GET", $"\"@target-uri\": {origin}{path}", "\"agni-action\": view",
            $"\"content-digest\": {digest}", $"\"@signature-params\": {parameters}");
        byte[] signatureBytes = signing.SignData(Encoding.UTF8.GetBytes(basis), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        ProgramMessage signed = new("GET", path, view.Name, digest, "agni=" + parameters, "agni=:" + Convert.ToBase64String(signatureBytes) + ":", default);
        var signature = ProgramSignature.Parse(signed.SignatureInput) ?? throw new InvalidDataException();
        yield return ("complete signed request", signature.Verify(signed, origin, registration));
        yield return ("different destination or registration",
            !signature.Verify(signed, "https://other.invalid", registration) && !signature.Verify(signed, origin, independent));
        foreach (var (offset, allowedTime) in new (long, bool)[] { (-1, false), (0, true), (299, true), (300, false), (301, false) })
        {
            yield return ("exact request time boundary", signature.Current(now.ToUnixTimeSeconds() + offset) == allowedTime);
        }

        foreach (string invalidInput in new[]
        {
            "", signed.SignatureInput + ";created=0", signed.SignatureInput + ", " + signed.SignatureInput,
            signed.SignatureInput.Replace("nonce=", "other=", StringComparison.Ordinal),
            signed.SignatureInput.Replace("created=", "created=0", StringComparison.Ordinal),
            signed.SignatureInput.Replace("ecdsa-p256-sha256", "unknown", StringComparison.Ordinal),
            signed.SignatureInput.Replace(" \"content-digest\"", "", StringComparison.Ordinal),
        })
        {
            yield return ("one canonical signature input", ProgramSignature.Parse(invalidInput) is null);
        }

        foreach (ProgramMessage different in new[]
        {
            signed with { Path = "/entry/13" }, signed with { Action = "rename" }, signed with { Method = "POST" },
            signed with { Content = "{}"u8.ToArray() }, signed with { ContentDigest = "" }, signed with { Signature = "" },
            signed with { SignatureInput = signed.SignatureInput.Replace(signature.Number, Guid.NewGuid().ToString("N"), StringComparison.Ordinal) },
        })
        {
            yield return ("bind the exact message", !signature.Verify(different, origin, registration));
        }

        string material = limited.PublicKeyId;
        foreach (var (caller, key, fingerprint, action, at, allowed) in new (ProgramIdentity, string, string, ProgramAction, DateTimeOffset, bool)[]
        {
            (program, id, material, view, now, true),
            (program, id, material, view, end.AddTicks(-1), true),
            (program, id, material, view, end, false),
            (program, id, material, view, now.AddTicks(-1), false),
            (other, id, material, view, now, false),
            (program, second, material, view, now, false),
            (program, id, "", view, now, false),
            (program, id, changed.PublicKeyId, view, now, false),
            (program, id, material, view with { Address = "GET /other" }, now, false),
            (program, id, material, view with { Name = "preview" }, now, false),
        })
        {
            using var link = registration.LinkWork(caller, key, fingerprint, action, catalog, at, cancellationToken);
            yield return ("only the reviewed program, registration, key and action during validity", allowed == (link is not null));
        }

        using var stale = registration.LinkWork(program, id, material, view, visitorCatalog, now, cancellationToken);
        yield return ("a revised caller rule closes an issued grant", stale is null);
        DateTimeOffset longerEnd = now.AddDays(8);
        await using ProgramRegistration longer = new(Plan(program, publicKey, longerEnd, view));
        TimeSpan warning = ReviewedProgramNotices.Advance;
        yield return ("unissued registration", !longer.NoticeDue(now.AddDays(1), warning));
        string longerId = longer.Issue(vote with { For = longer.ReviewId }, catalog, now) ?? throw new InvalidDataException();
        foreach ((DateTimeOffset check, bool due) in new[]
        {
            (now.AddDays(1).AddTicks(-1), false), (now.AddDays(1), true),
            (longerEnd.AddTicks(-1), true), (longerEnd, false),
        })
        {
            yield return ("seven days through the final tick", longer.NoticeDue(check, warning) == due);
        }

        yield return ("closed before the warning", await longer.CancelAsync(program, longerId, cancellationToken)
            && !longer.NoticeDue(now.AddDays(1), warning));
        yield return ("short registration due on issue", registration.NoticeDue(now, warning)
            && !registration.NoticeDue(now.AddTicks(-1), warning));
        TimeSpan advance = TimeSpan.FromHours(1);
        yield return ("notice window", !registration.NoticeDue(now, TimeSpan.FromMinutes(59))
            && registration.NoticeDue(now, advance) && !registration.NoticeDue(end, advance));
        using var running = registration.LinkWork(program, id, material, view, catalog, now, cancellationToken) ?? throw new InvalidDataException();
        using var unaffected = independent.LinkWork(program, second, material, view, catalog, now, cancellationToken) ?? throw new InvalidDataException();
        yield return ("wrong registration", !await registration.CancelAsync(other, id, cancellationToken)
            && !await registration.CancelAsync(program, second, cancellationToken) && !running.IsCancellationRequested);
        yield return ("cancel only this registration", await registration.CancelAsync(program, id, cancellationToken)
            && running.IsCancellationRequested && !unaffected.IsCancellationRequested);
        yield return ("repeat cancellation", await registration.CancelAsync(program, id, cancellationToken));
        using var late = registration.LinkWork(program, id, material, view, catalog, now, cancellationToken);
        yield return ("stays closed", late is null && !registration.NoticeDue(now, advance) && registration.Issue(vote, catalog, now) is null);
    }
}
