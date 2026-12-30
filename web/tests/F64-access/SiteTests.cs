using System.Globalization;
using System.Text.Json;
using Agni.TestRunner;
using Agni.Lock;
using Agni.Sql.Checks;
using AgniWeb.Data;
using AgniWeb.Data.Checks;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class SiteTests
{
    private static SiteAddress Good => new("GET", "/one", "everybody", [], [new("title", "text", 0, 10, false)], 0);

    private static SiteAddress Change => new("POST", "/two", "signed-in", [new("title", "text", 1, 10, false)], [], 100);

    [Test]
    private static Task Every_mistake_in_a_site_is_named(CancellationToken cancellationToken)
    {
        {
            foreach ((RegistrationDecision? decision, bool allowed) in new (RegistrationDecision?, bool)[]
            {
                (null, false), (new("site", "person", false), false),
                (new("other", "person", true), false), (new("Site", "person", true), false),
                (new("site", "person", true), true),
            })
            {
                Check.Equal(allowed, RegistrationOpening.IsOpen("site", decision));
            }

            foreach ((string website, string person) in new[] { (" ", "person"), ("site", "") })
            {
                bool refused = false;
                try
                {
                    _ = new RegistrationDecision(website, person, true);
                }
                catch (ArgumentException)
                {
                    refused = true;
                }

                Check.True(refused, "the website and the deciding person are required");
            }
        }

        foreach (string path in (string[])["/", "/a", "/a-b/c_d/9"])
        {
            Check.SameItems([], Problems([Good with { Path = path }, Change]), path);
        }

        SiteAddress keyed = DeclarationRows.View;
        Check.SameItems([], Problems([keyed]), "read address with a record number");
        foreach (SiteAddress wrong in new[]
        {
            keyed with { MostBytes = 1 }, keyed with { Method = "POST" }, keyed with { Takes = [] },
            keyed with { Path = "/entry/{other}" }, keyed with { Path = "/entry/{id}/more" },
            keyed with { Path = "//{id}" }, keyed with { Path = "/entry//{id}" },
            keyed with { Takes = [keyed.Takes[0] with { Personal = true }] },
            keyed with { Takes = [keyed.Takes[0] with { Kind = Field.TextKind }] },
        })
        {
            Check.Contains("wrong path", string.Join(" / ", Problems([wrong])));
        }

        foreach ((Site sample, string expected) in DeclarationRows.Samples())
        {
            (AddressBook book, IReadOnlyList<string> issues) = AddressBook.Read(sample, new Settings());
            Check.SameItems([], book.Names, expected);
            Check.Contains(expected, string.Join(" / ", issues));
        }

        (SiteAddress[] Addresses, string Problem)[] rows =
        [
            ([keyed, Good with { Path = "/entry/8" }], "overlaps"),
            ([keyed, keyed with { Path = "/entry/{key}", Takes = [keyed.Takes[0] with { Name = "key" }] }], "overlaps"),
            ([Good with { Access = "" }], "does not say who may use it"),
            ([Good with { Access = " " }], "does not say who may use it"),
            ([Good with { Access = null! }], "does not say who may use it"),
            ([Good with { Access = "nobody-has-this" }], "no person has this role"),
            ([Good with { Access = "Everybody" }], "no person has this role"),
            ([Good, Good with { Access = "signed-in" }], "Address 2 (GET /one) is the same as address 1"),
            ([Good with { Method = "HEAD" }], "answered through GET"),
            ([Good with { Method = "get" }], "unknown method"),
            ([Good with { Method = "TRACE" }], "unknown method"),
            ([Good with { Path = "" }], "wrong path"),
            ([Good with { Path = "one" }], "wrong path"),
            ([Good with { Path = "/One" }], "wrong path"),
            ([Good with { Path = "/one/" }], "wrong path"),
            ([Good with { Path = "//" }], "wrong path"),
            ([Good with { Path = "/a//b" }], "wrong path"),
            ([Good with { Path = "/a/../b" }], "wrong path"),
            ([Good with { Path = "/%61" }], "wrong path"),
            ([Good with { Path = "/a?b" }], "wrong path"),
            ([Good with { Path = "/\u00e9" }], "wrong path"),
            ([Good with { Takes = [new("title", "text", 0, 1, false)] }], "GET takes none"),
            ([Change with { MostBytes = -1 }], "below zero"),
            ([Change with { MostBytes = 0 }], "takes data, but its size limit is 0"),
            ([Change with { MostBytes = 5 }], "size limit is too small"),
            ([Change with { MostBytes = new Settings().BodyBytes + 1 }], "above 1048576 bytes"),
            ([Change with { Takes = [new("", "text", 0, 1, false)] }], "wrong name"),
            ([Change with { Takes = [new("a b", "text", 0, 1, false)] }], "wrong name"),
            ([Change with { Takes = [new("a", "text", 0, 1, false), new("A", "text", 0, 1, false)] }], "already used"),
            ([Change with { Gives = [new("a", "number", 2, 1, false)] }], "least is above its most"),
            ([Change with { Gives = [new("a", "text", -1, 1, false)] }], "length below zero"),
            ([Change with { Gives = [new("a", "picture", 0, 1, false)] }], "unknown kind"),
            ([null!], "Address 1 is empty"),
            ([.. Enumerable.Range(0, 1001).Select(static place => Good with { Path = "/p" + place })], "more than 1,000 addresses"),
        ];
        Check.Contains("no address", string.Join(" / ", Problems([])));
        Check.Contains("above the most that an answer may have", string.Join(" / ", AddressBook.Read(new Site(0, [Good with { Gives = [new("title", "text", 2_000, 3_000, false)] }], []), new Settings { AnswerBytes = 1024 }).Problems));
        foreach (int port in (int[])[2049, 6000, 6667, 10_080])
        {
            Check.Contains("Browsers refuse to open", string.Join("", AddressBook.Read(new Site(port, [Good], []), new Settings()).Problems));
        }

        foreach (int port in (int[])[-1, 80, 1023, 65_536])
        {
            Check.Contains("from 1024 to 65535", string.Join(" / ", AddressBook.Read(new Site(port, [Good], []), new Settings()).Problems));
        }

        foreach ((SiteAddress[] addresses, string problem) in rows)
        {
            IReadOnlyList<string> found = Problems(addresses);
            Check.Equal(1, found.Count, problem + " / " + string.Join(" / ", found));
            Check.Contains(problem, found[0]);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static Task Every_mistake_in_the_people_is_named(CancellationToken cancellationToken)
    {
        {
            var storedRecipientRows = new (
                string Name,
                StoredRecipientAddress[]? Stored,
                StoredRecipientStatus Expected,
                string? Address)[]
            {
                ("selected", [new("account-1", "one@example.invalid")], StoredRecipientStatus.Selected, "one@example.invalid"),
                ("null list", null, StoredRecipientStatus.Missing, null),
                ("no storedRecipientRows", [], StoredRecipientStatus.Missing, null),
                ("blank address", [new("account-1", " ")], StoredRecipientStatus.Empty, null),
                ("two storedRecipientRows", [new("account-1", "one@example.invalid"), new("account-1", "two@example.invalid")], StoredRecipientStatus.Multiple, null),
                ("joined addresses", [new("account-1", "one@example.invalid,two@example.invalid")], StoredRecipientStatus.Multiple, null),
                ("other account", [new("account-2", "two@example.invalid")], StoredRecipientStatus.Mismatched, null),
                ("line break", [new("account-1", "one@example.invalid\r\nBcc:two@example.invalid")], StoredRecipientStatus.Malformed, null)
            };

            foreach (var row in storedRecipientRows)
            {
                var result = StoredRecipient.Select("account-1", row.Stored);

                Check.Equal(row.Expected, result.Status);
                Check.True(string.Equals(row.Address, result.Address, System.StringComparison.Ordinal), row.Name);
                Check.True(result.IsSelected == (row.Address is not null), row.Name);
            }
        }

        {
            var changedAt = new System.DateTimeOffset(2026, 1, 2, 3, 4, 5, System.TimeSpan.Zero);
            var accountNoticeRows = new (string? AccountId, string? EventId, System.DateTimeOffset ChangedAt, string? RejectedParameter)[]
            {
                ("acct-001", "evt-001", changedAt, null),
                (null, "evt-001", changedAt, "accountId"),
                ("acct-001", " ", changedAt, "eventId"),
                ("acct-001", "evt-001", default, "changedAt"),
            };

            foreach (var row in accountNoticeRows)
            {
                AccountNotice? notice = null;
                string? rejectedParameter = null;

                try
                {
                    notice = AccountNotice.CreateForConfirmedChange(
                        row.AccountId!,
                        row.EventId!,
                        row.ChangedAt);
                }
                catch (System.ArgumentException exception)
                {
                    rejectedParameter = exception.ParamName;
                }

                Check.Equal(row.RejectedParameter, rejectedParameter);

                if (row.RejectedParameter is null)
                {
                    Check.True(notice is not null, "A confirmed change must create a notice.");
                    Check.Equal(row.AccountId, notice?.AccountId);
                    Check.Equal(row.EventId, notice?.EventId);
                    Check.True(notice?.ChangedAt == row.ChangedAt, "The change time must be preserved.");
                }
                else
                {
                    Check.True(notice is null, "Invalid input must not create a notice.");
                }
            }
        }

        (TestPerson[] People, string Problem)[] rows =
        [
            ([new("", [])], "is empty"),
            ([new(" zoe", [])], "spaces at its ends"),
            ([new("a\nb", [])], "cannot be seen"),
            ([new("zoe", []), new("zoe", [])], "Person 2 has the same name as person 1"),
            ([new("zoe", []), new("Zoe", [])], "Person 2 has the same name as person 1"),
            ([new("zoe", [""])], "empty role"),
            ([new("zoe", ["staff "])], "spaces at its ends"),
            ([new("zoe", ["st\u200baff"])], "cannot be seen"),
            ([new("z\u202eoe", [])], "cannot be seen"),
            ([new("z\u3164oe", [])], "cannot be seen"),
            ([new("z\u2800oe", [])], "cannot be seen"),
            ([new("z\ufe0foe", [])], "cannot be seen"),
            ([new("z\udb40\udc41oe", [])], "cannot be seen"),
            ([new(new string('z', 201), [])], "too long"),
            ([new("zoe", ["everybody"])], "fixed meaning"),
            ([new("zoe", ["signed-in"])], "fixed meaning"),
        ];
        foreach ((TestPerson[] people, string problem) in rows)
        {
            IReadOnlyList<string> found = AddressBook.Read(new Site(0, [Good], people), new Settings()).Problems;
            Check.Equal(1, found.Count, problem);
            Check.Contains(problem, found[0]);
            Check.DoesNotContain("zoe", found[0]);
        }

        return Task.CompletedTask;
    }

    [Test]
    private static async Task A_wrong_site_does_not_start_and_names_all_mistakes(CancellationToken cancellationToken)
    {
        Site site = new(0, [Good with { Access = "" }, Change with { Access = "unknown" }, Change], []);
        (int exitCode, string screen, string folder) = await WebSite.RefusedAsync(site, "copies = 2", cancellationToken);
        try
        {
            Check.Equal(1, exitCode);
            string[] details = [.. (await File.ReadAllLinesAsync(Path.Combine(folder, "logs", "security.log"), cancellationToken)).Select(static line => JsonElement.Parse(line).GetProperty("detail").GetString() ?? "")];
            Check.Equal(3, details.Length);
            foreach (string problem in (string[])["who may use it", "no person has this role", "is the same as address 2"])
            {
                Check.Contains(problem, screen);
                Check.Contains(problem, string.Join('\n', details));
            }

            Check.DoesNotContain("website is running", screen);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Site declared = DeclarationRows.Samples().First().Site;
        Declarations source = declared.Declarations.Deserialize(DeclarationJson.Default.Declarations)! with { MostRows = 2 };
        Site Sample(Declarations data) => declared with { Declarations = JsonSerializer.SerializeToElement(data, DeclarationJson.Default.Declarations) };
        declared = Sample(source);
        (exitCode, screen, folder) = await WebSite.RefusedAsync(declared, "copies = 1", cancellationToken);
        try
        {
            Check.Equal(1, exitCode);
            Check.Contains("needs a human-reviewed permission file", screen);
            Check.Contains("Proposed permissions only", screen);
            Check.DoesNotContain("website is running", screen);
            string path = Path.Combine(folder, PermissionReview.FileName);
            Check.True(!File.Exists(path), "the site cannot grant its own review");
            using StringWriter proposal = new(CultureInfo.InvariantCulture);
            using StringWriter notes = new(CultureInfo.InvariantCulture);
            var missing = await ApprovedActions.CheckAsync(declared, new Settings(), folder, notes, proposal, TimeProvider.System, cancellationToken);
            Check.True(missing.Approved is null, "no review");
            Check.DoesNotContain("sample", proposal.ToString());
            Check.DoesNotContain("actors", proposal.ToString());
            Check.Contains("current proof", notes.ToString());
            PermissionReview draft = JsonSerializer.Deserialize(proposal.ToString(), DeclarationJson.Default.PermissionReview)!;
            DateTimeOffset then = DateTimeOffset.UnixEpoch.AddYears(50);
            HumanReview person = new("test-reviewer", then, draft.RulesId);
            PermissionReview reviewed = draft with { ActionReview = person, PublicReview = person with { For = draft.PublicId } };
            foreach ((PermissionReview copy, string error) in new (PermissionReview, string)[]
            {
                (draft, "actions need"),
                (reviewed with { ActionReview = person with { At = DateTimeOffset.MaxValue } }, "actions need"),
                (reviewed with { ActionReview = person with { Reviewer = "" } }, "actions need"),
                (reviewed with { PublicReview = null }, "public addresses"),
                (reviewed with { PublicReview = person }, "public addresses"),
                (reviewed with { Rules = draft.Rules with { MostRows = 99 } }, "permissions changed"),
            })
            {
                Check.Contains(error, draft.Problem(copy, DateTimeOffset.UtcNow) ?? "");
                var untrusted = PermissionProposal.Prepare(draft.Rules, copy, then, cancellationToken)!;
                foreach (string description in new[] { untrusted.Description, untrusted.ActionDescription, untrusted.PublicDescription })
                {
                    Check.Contains("No matching reviewed copy", description);
                    Check.DoesNotContain("Previously", description);
                }

                Check.Equal(proposal.ToString().TrimEnd(), untrusted.Document);
                Check.Equal(draft.RulesId, untrusted.RulesId);
                Check.Equal(draft.PublicId, untrusted.PublicId);
            }

            foreach (string broken in new[] { "", "{}", "null", "{", proposal.ToString().Replace("\"version\": 1", "\"version\": 1, \"version\": 1", StringComparison.Ordinal) })
            {
                await File.WriteAllTextAsync(path, broken, cancellationToken);
                var bad = await PermissionReview.ReadAsync(folder, cancellationToken);
                Check.True(bad.Saved is null && bad.Error is not null, "invalid file refused");
            }

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(reviewed, DeclarationJson.Default.PermissionReview), cancellationToken);
            var proposedFiles = new FileOperations("documents", "attach", "download", "withdraw", "Text", 5, 1, "/upload", "/file", "/file");
            var save = new SavedChange("tally", Guid.NewGuid(), Change with { Path = "/tally" }, 300000, 128, "/prepare");
            var proposedServiceCall = new CallPolicy("lookup", "https://service.example/status", "GET", [], Good.Gives, 0, 256, false);
            var approvedLookup = new CallRoute(Good with { Path = "/lookup", Access = SiteAddress.SignedIn }, ["lookup"]);
            var proposedOperations = new OperationPlan([proposedFiles], [save], [proposedServiceCall]) { CallRoutes = [approvedLookup] };
            var extended = Sample(source with { Operations = proposedOperations });
            Check.True(DeclarationCheck.Validate(extended, new Settings(), out var checkedPlan).Count == 0, "named operations");
            var proposalWithServices = PermissionReview.Proposed(PermissionRules.From(extended, checkedPlan!));
            var descriptionWithServices = PermissionProposal.Prepare(proposalWithServices.Rules, reviewed, then, cancellationToken)!;
            Check.Contains("/prepare", descriptionWithServices.ActionDescription);
            Check.Contains("GET /lookup", descriptionWithServices.ActionDescription);
            Check.Contains("select an outside call from lookup", descriptionWithServices.ActionDescription);
            Check.Contains("/upload", descriptionWithServices.ActionDescription);
            Check.Contains("Upload requires attach", descriptionWithServices.ActionDescription);
            Check.Contains("300000 milliseconds", descriptionWithServices.ActionDescription);
            Check.Contains("https://service.example/status", descriptionWithServices.ActionDescription);
            Check.Equal(reviewed.PublicId, proposalWithServices.PublicId);
            Check.True(proposalWithServices.Problem(reviewed, then) is not null, "new operations need approval");
            var acceptedPlan = proposalWithServices with
            {
                ActionReview = person with { For = proposalWithServices.RulesId }, PublicReview = reviewed.PublicReview,
            };
            foreach (var changedOperations in new[]
            {
                proposedOperations with { CallRoutes = null },
                proposedOperations with { Files = [proposedFiles with { Read = "shared" }] },
                proposedOperations with { Files = [proposedFiles with { RemovePath = "/withdraw" }] },
                proposedOperations with { Changes = [save with { PreparePath = "/number" }] },
                proposedOperations with { Changes = [save with { RetentionMs = 300001 }] },
                proposedOperations with { Calls = [proposedServiceCall with { Address = "https://service.example/changedOperations" }] }
            })
            {
                var alteredRules = PermissionReview.Proposed(proposalWithServices.Rules with { Operations = changedOperations });
                Check.True(alteredRules.Problem(acceptedPlan, then) is not null, "fresh permission required");
            }

            foreach (var invalidPlan in new[]
            {
                proposedOperations with { CallRoutes = [approvedLookup with { Calls = [] }] },
                proposedOperations with { CallRoutes = [approvedLookup with { Calls = ["Lookup"] }] },
                proposedOperations with { CallRoutes = [approvedLookup with { Calls = ["lookup", "lookup"] }] },
                proposedOperations with { CallRoutes = [approvedLookup with { Address = Good }] },
                proposedOperations with { CallRoutes = [approvedLookup with { Address = Change }] },
                proposedOperations with { CallRoutes = [approvedLookup, approvedLookup] },
                proposedOperations with { Calls = [proposedServiceCall with { Gives = [Good.Gives[0] with { Personal = true }] }] },
                proposedOperations with { Calls = [proposedServiceCall with { Name = "Documents" }] },
                proposedOperations with { Changes = [save with { RetentionMs = 0 }] },
                proposedOperations with { Changes = [save with { PreparePath = "/upload" }] },
                proposedOperations with { Files = [proposedFiles with { ReadPath = "invalid" }] },
                proposedOperations with { Files = [proposedFiles with { Read = "" }] },
                proposedOperations with { Calls = [proposedServiceCall with { Address = "http://service.example/" }] },
            })
            {
                Check.True(!invalidPlan.Valid(), "incomplete service rules");
            }

            var snapshot = PermissionProposal.Prepare(draft.Rules, reviewed, then, cancellationToken)!;
            Check.Contains("Unchanged", snapshot.Description);
            Check.DoesNotContain("Previously", snapshot.Description);
            Check.DoesNotContain(person.Reviewer, snapshot.Description);
            Check.Contains("owner field owner_id", snapshot.Description);
            Check.Contains("a verified person who owns the record OR is linked to the record via editor", snapshot.ActionDescription);
            foreach ((Reason reason, string meaning) in new (Reason, string)[]
            {
                (new Owner(), "owns the record"),
                (new Role("reader"), "has the role \"reader\""),
            })
            {
                ActionRoute routeToReview = source.Routes[1];
                var actionToReview = routeToReview.Actions[0] with { Allow = new Identified([reason]) };
                var single = routeToReview with { Actions = [actionToReview] };
                var text = new System.Text.StringBuilder();
                ReviewOutput.DescribeRoute(text, single);
                Check.Contains("a verified person who " + meaning + ".", text.ToString());
                Check.DoesNotContain(" OR ", text.ToString());
            }

            Check.Contains("membership for space_id", snapshot.Description);
            Check.Contains("Write label [text length 1 to 80]", snapshot.Description);
            Check.Contains("label (personal)", snapshot.Description);
            Check.Contains("Public addresses need separate review", snapshot.Description);
            Check.Contains(snapshot.ActionDescription, snapshot.Description);
            Check.Contains("membership for space_id", snapshot.ActionDescription);
            Check.Contains("Write label [text length 1 to 80]", snapshot.ActionDescription);
            Check.DoesNotContain("row limit", snapshot.PublicDescription);
            Check.DoesNotContain("Action permissions", snapshot.PublicDescription);
            Check.DoesNotContain("owner field", snapshot.PublicDescription);
            foreach (string mobile in new[] { snapshot.ActionDescription, snapshot.PublicDescription })
            {
                Check.Contains("Public addresses need separate review", mobile);
                Check.Contains("Unchanged", mobile);
                Check.DoesNotContain(person.Reviewer, mobile);
                Check.DoesNotContain(snapshot.RulesId, mobile);
                Check.DoesNotContain(snapshot.PublicId, mobile);
                Check.DoesNotContain("JSON", mobile);
                Check.DoesNotContain("Use reviewer", mobile);
                Check.DoesNotContain("operator installs", mobile);
            }

            var reordered = PermissionRules.From(declared, source with { Routes = [.. source.Routes.Reverse()] });
            var equivalent = PermissionProposal.Prepare(reordered, reviewed, then, cancellationToken)!;
            Check.Equal(snapshot.Document, equivalent.Document);
            Check.Equal(snapshot.Description, equivalent.Description);
            Check.Equal(snapshot.ActionDescription, equivalent.ActionDescription);
            Check.Equal(snapshot.PublicDescription, equivalent.PublicDescription);
            var reduced = PermissionProposal.Prepare(reordered with { MostRows = 1 }, reviewed, then, cancellationToken)!;
            Check.Contains("row limit per request changes from 2 to 1.", reduced.ActionDescription);
            Check.Equal(snapshot.PublicDescription, reduced.PublicDescription);
            SiteAddress firstPublic = reordered.PublicAddresses[0];
            Field shown = firstPublic.Gives.Single();
            foreach ((SiteAddress revised, string expected) in new[]
            {
                (firstPublic with { MostBytes = 4096 }, "4096 bytes"),
                (firstPublic with { Gives = [shown with { Personal = true, Most = 51 }] }, "label (personal) [text length 1 to 51]"),
                (firstPublic with { Gives = [shown with { Least = 2 }] }, "text length 2 to 80"),
            })
            {
                var revisedRules = reordered with { PublicAddresses = [revised, .. reordered.PublicAddresses.Skip(1)] };
                var change = PermissionProposal.Prepare(revisedRules, reviewed, then, cancellationToken)!;
                foreach (string description in new[] { change.Description, change.ActionDescription, change.PublicDescription })
                {
                    Check.Contains(firstPublic.Name, description);
                    Check.Contains("Previously", description);
                    Check.Contains("  Proposed", description);
                    Check.Contains(expected, description);
                }

                Check.True(change.PublicId != snapshot.PublicId && change.RulesId != snapshot.RulesId, expected);
                Check.DoesNotContain(expected, snapshot.Description);
            }

            var noPublic = PermissionProposal.Prepare(reordered with { PublicAddresses = [] }, reviewed, then, cancellationToken)!;
            Check.Contains("Removed", noPublic.Description);
            Check.Contains(firstPublic.Name, noPublic.Description);
            Check.Contains("Removed", noPublic.PublicDescription);
            Check.Contains(firstPublic.Name, noPublic.PublicDescription);
            Check.Contains("No public addresses are proposed.", noPublic.PublicDescription);
            var malformed = reviewed with { Rules = reviewed.Rules with { Routes = [null!] } };
            Check.Contains("No matching reviewed copy", PermissionProposal.Prepare(reordered, malformed, then, cancellationToken)!.Description);
            ActionRoute route = source.Routes[1];
            RowAction rename = route.Actions.Single();
            foreach (Declarations updated in new[]
            {
                source with { MostRows = 1 },
                source with { Routes = [.. source.Routes.Skip(1)] },
                source with { Routes = [.. source.Routes, route with { Address = route.Address with { Path = "/also" } }] },
                source with { Routes = [source.Routes[0], route with { Actions = [rename with { RequireAll = [] }] }, source.Routes[2]] },
                source with { Routes = [source.Routes[0], route with { Actions = [rename with { Allow = new PublicAccess() }] }, source.Routes[2]] },
            })
            {
                var changed = await ApprovedActions.CheckAsync(Sample(updated), new Settings(), folder, notes, TextWriter.Null, TimeProvider.System, cancellationToken);
                Check.True(changed.Approved is null, "changed rules cannot be used");
                Check.Contains("permissions changed", changed.Problems.Single());
            }

            Check.Contains("row limit per request changes from 2 to 1.", notes.ToString());
            Check.Contains("Previously", notes.ToString());
            Check.Contains("  Proposed", notes.ToString());
            Check.Contains("New  ", notes.ToString());
            Check.Contains("Changed", notes.ToString());
            Check.Contains("Removed", notes.ToString());
            var unchanged = await ApprovedActions.CheckAsync(Sample(source with { Routes = [.. source.Routes.Reverse()] }),
                new Settings(), folder, notes, TextWriter.Null, TimeProvider.System, cancellationToken);
            ApprovedActions approved = unchanged.Approved ?? throw new InvalidDataException(string.Join(" ", unchanged.Problems));
            StartOrder start = new(declared, "", folder, "", []);
            Check.Contains("independently approved", (await AddressBook.StartAsync(start, new Settings(), cancellationToken)).Problems.Single());
            Check.Contains("no action declarations", (await AddressBook.StartAsync(start with { Site = WebSite.Usual }, new Settings(), cancellationToken)).Problems.Single());
            TestPerson verified = declared.People.Single();
            Check.True(approved.Begin("POST /rename", null, ActionSamples.Input) is null, "sign-in required");
            Check.True(approved.Begin("POST /rename", new("sample", []), ActionSamples.Input) is null, "verified object required");
            Check.True(approved.Begin("POST /rename", verified, """{"id":12,"label":"new","owner_id":2}""") is null, "undeclared input");

            ActionRoute firstRoute = source.Routes[0];
            ActionRoute programRoute = firstRoute with { Actions = [firstRoute.Actions.Single() with { Allow = new ProgramAccess() }] };
            Declarations programRules = source with { Routes = [programRoute, .. source.Routes.Skip(1)] };
            Site programSite = Sample(programRules);
            using StringWriter programNotes = new(CultureInfo.InvariantCulture);
            var oldProgramReview = await ApprovedActions.CheckAsync(programSite, new Settings(), folder, programNotes, TextWriter.Null,
                TimeProvider.System, cancellationToken);
            Check.True(oldProgramReview.Approved is null, "the same action for a different caller needs another review");
            Check.Contains("separate operator grant", programNotes.ToString());
            Check.Contains("view on entry for anyone", programNotes.ToString());
            Check.Contains("view on entry for a verified program", programNotes.ToString());
            string programFolder = Directory.CreateDirectory(Path.Combine(folder, "program")).FullName;
            PermissionReview programDraft = PermissionReview.Proposed(PermissionRules.From(programSite, programRules));
            PermissionReview accepted = programDraft with { ActionReview = person with { For = programDraft.RulesId }, PublicReview = reviewed.PublicReview };
            await File.WriteAllTextAsync(Path.Combine(programFolder, PermissionReview.FileName),
                JsonSerializer.Serialize(accepted, DeclarationJson.Default.PermissionReview), cancellationToken);
            var checkedSite = await ApprovedActions.CheckAsync(programSite, new Settings(), programFolder, TextWriter.Null,
                TextWriter.Null, TimeProvider.System, cancellationToken);
            ApprovedActions programActions = checkedSite.Approved ?? throw new InvalidDataException(string.Join(" ", checkedSite.Problems));
            Check.True(!ActionReads.Supported(programActions, guestVerifier: true), "the visitor channel cannot serve program actions");
            foreach (TestPerson? visitor in new TestPerson?[] { null, verified })
            {
                using var visit = programActions.Begin(programRoute.Address.Name, visitor, """{"id":12}""");
                ActionSamples operations = new();
                Check.True(visit is null || await visit.RunAsync("view", operations, null, cancellationToken) is null && operations.Last is null,
                    "ordinary visits cannot run a program action");
            }

            CommandCatalog? previousCatalog = null;
            foreach (RowProvider provider in Enum.GetValues<RowProvider>())
            {
                var (database, baseline) = CommandSamples.CatalogInputs(approved, provider);
                string savedCheck = database.ToText();
                var setup = CommandCatalog.Check(approved, provider, savedCheck, [baseline], cancellationToken);
                CommandCatalog catalog = setup.Catalog ?? throw new InvalidDataException(setup.Problem);
                Check.Equal(3, catalog.Operations.Count);
                Check.Equal(2, database.Commands.Count);
                Check.True(catalog.Ids["view"] != catalog.Ids["preview"], "one statement still has two distinct action identities");
                var checkedPrograms = CommandCatalog.Check(programActions, provider, savedCheck, [baseline], cancellationToken);
                CommandCatalog programCatalog = checkedPrograms.Catalog ?? throw new InvalidDataException(checkedPrograms.Problem);
                Check.Equal(catalog.Ids["view"], programCatalog.Ids["view"]);
                string grantContract = JsonSerializer.Serialize(new
                {
                    sheetVersion = 1,
                    functions = Array.Empty<string>(),
                    foreign = Array.Empty<string>(),
                    assumptionCount = 0,
                    databaseCommands = baseline.LibraryTexts.Select(static entry => new
                    {
                        use = entry.Changes ? "change" : "read",
                        command = entry.Written,
                    }),
                });
                ProgramSite grantSite = new(programSite, programFolder, savedCheck, [grantContract]);
                await foreach (var (reason, passed) in ProgramRows.Registrations(grantSite, programActions, programCatalog, approved, catalog,
                    previousCatalog, person, cancellationToken))
                {
                    Check.True(passed, reason);
                }

                previousCatalog = programCatalog;
                CheckedOperation entry = catalog.Operations["view"];
                Check.True(!entry.NeedsActor && !entry.Changes && entry.MostRows == 1, "public read metadata");
                Check.SameItems<Source>(provider == RowProvider.SqlServer ? [Source.Limit, Source.Input] : [Source.Input, Source.Limit],
                    entry.Slots.Select(static a => a.From));
                CheckedOperation previewPlan = catalog.Operations["preview"];
                Check.True(ActionReads.Supported(approved, guestVerifier: true), "proof provider available");
                Guid reference = Guid.NewGuid();
                GuestGrant grant = new("preview", "entry", 12L);
                foreach (var (ticket, permission, changing, guestAllowed) in new (string?, GuestGrant?, bool, bool)[]
                {
                    (null, grant, false, false),
                    ("blue-pass", grant, false, true),
                    ("blue-pass", grant with { Action = "view" }, false, false),
                    ("blue-pass", grant with { Table = "other" }, false, false),
                    ("blue-pass", grant with { Record = 13L }, false, false),
                    ("blue-pass", grant with { Record = "12" }, false, false),
                    ("green-pass", null, false, false),
                    ("blue-pass", grant, true, false),
                    ("blue-pass", grant with { HistoryReference = Guid.Empty }, true, false),
                    ("blue-pass", grant with { HistoryReference = reference }, true, true),
                    (reference.ToString(), grant with { HistoryReference = reference }, true, false),
                    (null, null, false, false),
                })
                {
                    var guestPlan = previewPlan with { Changes = changing };
                    DataOperation bound = guestPlan.Bind((_, _) => Task.FromResult(permission), (_, _, _, history, _) =>
                    {
                        Check.True(guestAllowed && history == (changing ? $"guest-{reference:N}" : null), "guest history reference");
                        return Task.FromResult<string[]?>([ActionSamples.Result]);
                    });
                    object[] values = provider == RowProvider.SqlServer ? [1L, 12L] : [12L, 1L];
                    Check.Equal(guestAllowed, await bound.Run(null, 1, values, ticket, cancellationToken) is not null);
                    Check.True(await bound.Run(41L, 1, values, ticket, cancellationToken) is null, "guest has no account number");
                }

                CheckedOperation write = catalog.Operations["rename"];
                Check.True(write.NeedsActor && write.Changes && write.MostRows == 1, "identified change metadata");
                Check.SameItems<Source>([Source.Input, Source.Input, Source.Actor, Source.Actor, Source.Actor],
                    write.Slots.Select(static a => a.From));
                Check.Equal("label", write.Slots[0].Input!.Name);
                Check.Equal("id", write.Slots[1].Input!.Name);
                BaselineLibraryText last = baseline.LibraryTexts[^1];
                foreach (Baseline incomplete in new[]
                {
                    baseline with { ExamplesOnly = true },
                    baseline with { LibraryTexts = [.. baseline.LibraryTexts.SkipLast(1)] },
                    baseline with { LibraryTexts = [.. baseline.LibraryTexts.SkipLast(1), last with { Changes = !last.Changes }] },
                    baseline with { LibraryTexts = [.. baseline.LibraryTexts.SkipLast(1), last with { Written = last.Written + " " }] },
                    baseline with { LibraryTexts = [.. baseline.LibraryTexts.SkipLast(1), last with { Package = "Other" }] },
                })
                {
                    var denied = CommandCatalog.Check(approved, provider, savedCheck, [incomplete], cancellationToken);
                    Check.True(denied.Catalog is null, "an incomplete review cannot activate a subset");
                    Check.Contains("human approval", denied.Problem!);
                }

                DescribedCommand update = database.Commands.Single(static c => c.Use == SqlUse.Change);
                DatabaseDescription Replace(DescribedCommand revised) => database with
                {
                    Commands = [.. database.Commands.Where(static c => c.Use == SqlUse.Read), revised],
                };
                foreach (string mismatch in new[]
                {
                    "{}",
                    (database with { HasChangeRecord = false }).ToText(),
                    (database with { Commands = [.. database.Commands.Skip(1)] }).ToText(),
                    (database with { Commands = [.. database.Commands, update] }).ToText(),
                    Replace(update with { Values = [.. update.Values.Skip(1)] }).ToText(),
                    Replace(update with { Values = [.. update.Values.Reverse()] }).ToText(),
                    Replace(update with { Sent = update.Sent + " " }).ToText(),
                    Replace(update with { Columns = [update.Columns[0] with { Name = "other" }] }).ToText(),
                    Replace(update with { Columns = [update.Columns[0] with { MayBeEmpty = true }] }).ToText(),
                    Replace(update with { Columns = [update.Columns[0] with { Type = "bigint" }] }).ToText(),
                })
                {
                    var denied = CommandCatalog.Check(approved, provider, mismatch, [baseline], cancellationToken);
                    Check.True(denied.Catalog is null && denied.Problem is not null, "incompatible saved check");
                }

                RowProvider different = provider == RowProvider.Sqlite ? RowProvider.Postgres : RowProvider.Sqlite;
                Check.True(CommandCatalog.Check(approved, different, savedCheck, [baseline], cancellationToken).Catalog is null, "provider identity");
                ActionSamples store = new() { Provider = provider };
                using ActionVisit visit = approved.Begin("POST /rename", verified, ActionSamples.Input)!;
                Check.True(await visit.RunAsync("view", store, null, cancellationToken) is null, "wrong route");
                store.Reviewed = false;
                Check.True(await visit.RunAsync("rename", store, null, cancellationToken) is null && store.Last is null, "no command approval");
                store.Reviewed = true;
                Check.SameItems([ActionSamples.Result], (await visit.RunAsync("rename", store, null, cancellationToken))!);
                ActionSql sql = store.Last!;
                Check.Equal(41L, sql.Actor);
                Check.Equal(catalog.Ids["rename"], LocalOperations.CommandId(provider, "rename", sql.Text, sql.Changes));
                Check.Contains("membership", sql.Text);
                Check.Contains("editable", sql.Text);
                Check.Contains("owner_id", sql.Text);
                Check.Contains(" or exists", sql.Text);
                Check.DoesNotContain("new title", sql.Text);
                Check.SameItems<object>(["new title", 12L, 41L, 41L, 41L], sql.Values);
                using ActionVisit preview = approved.Begin("GET /preview/{id}", null, """{"id":12}""")!;
                Check.True(await preview.RunAsync("preview", store, null, cancellationToken) is null, "proof needed");
                Check.SameItems([ActionSamples.Result], (await preview.RunAsync("preview", store, "blue-pass", cancellationToken))!);
                store.Current = false;
                Check.True(await preview.RunAsync("preview", store, "blue-pass", cancellationToken) is null, "proof expired");
                using ActionVisit view = approved.Begin("GET /entry/{id}", null, """{"id":12}""")!;
                Check.SameItems([ActionSamples.Result], (await view.RunAsync("view", store, null, cancellationToken))!);
                Check.Contains("published", store.Last!.Text);
                store.Rows = ["""{"label":"x","owner_id":1}"""];
                Check.True(await view.RunAsync("view", store, null, cancellationToken) is null, "extra output");
            }

            int executed = 0;
            string mark = new('a', 64);
            DataOperation read = new("view", mark, true, 1, [new(Source.Input, DeclarationRows.View.Takes[0]), new(Source.Actor), new(Source.Limit)],
                (actor, limit, values, _, stop) =>
                {
                    stop.ThrowIfCancellationRequested();
                    if (values[0] is 14L)
                    {
                        throw new RowPolicyRefusalException();
                    }

                    executed++;
                    Check.True(actor == 41 && limit == 1 && values.SequenceEqual([12L, 41L, 1L]), "only bound values");
                    return Task.FromResult<string[]?>([ActionSamples.Result]);
                });
            DataEndpoint endpoint = new([read]);
            string call = $$"""{"action":"view","commandId":"{{mark}}","actor":41,"limit":1,"values":[12,41,1]}""";
            string intervention = call.Replace("[12,", "[14,", StringComparison.Ordinal);
            foreach ((string text, bool permitted) in new[]
            {
                (call, true),
                (intervention, false),
                (call.Replace("view", "other", StringComparison.Ordinal), false),
                (call.Replace(mark, new string('b', 64), StringComparison.Ordinal), false),
                (call.Replace(":41", ":null", StringComparison.Ordinal), false),
                (call.Replace(":41", ":0", StringComparison.Ordinal), false),
                (call.Replace("[12,41,1]", "[12,42,1]", StringComparison.Ordinal), false),
                (call.Replace("[12,41,1]", "[12,41,2]", StringComparison.Ordinal), false),
                (call.Replace("[12,41,1]", "[100,41,1]", StringComparison.Ordinal), false),
                (call.Replace("[12,41,1]", "[12,41]", StringComparison.Ordinal), false),
                (call.Replace("[12,", "[\"12\",", StringComparison.Ordinal), false),
                (call.Replace(":1,", ":2,", StringComparison.Ordinal), false),
                (call.Replace("{", "{\"action\":\"view\",", StringComparison.Ordinal), false),
                (call.Replace("{", "{\"sql\":\"unused\",", StringComparison.Ordinal), false),
                ("{}", false),
            })
            {
                using MemoryStream incoming = new();
                using MemoryStream outgoing = new();
                byte[] tag = new byte[TaggedFrame.TagBytes];
                tag[0] = 123;
                await TaggedFrame.WriteAsync(incoming, tag, System.Text.Encoding.UTF8.GetBytes(text), cancellationToken);
                incoming.Position = 0;
                await endpoint.ServeOnceAsync(incoming, outgoing, cancellationToken);
                outgoing.Position = 0;
                var result = await TaggedFrame.ReadAsync(outgoing, cancellationToken);
                Check.True(result.Tag.Span.SequenceEqual(tag), "reply belongs to this call");
                JsonElement answer = JsonElement.Parse(result.Content.Span);
                Check.Equal(text == intervention, answer.TryGetProperty("policyRefused", out var refused) && refused.GetBoolean());
                Check.Equal(permitted, answer.GetProperty("completed").GetBoolean());
                Check.Equal(permitted ? 1 : 0, answer.GetProperty("rows").GetArrayLength());
            }

            Check.Equal(1, executed);
            using ActionVisit shared = approved.Begin("GET /entry/{id}", null, """{"id":12}""")!;
            ActionSamples busy = new() { Wait = new(TaskCreationOptions.RunContinuationsAsynchronously) };
            Task<IReadOnlyList<string>?> first = shared.RunAsync("view", busy, null, cancellationToken);
            Task<IReadOnlyList<string>?> second = shared.RunAsync("view", busy, null, cancellationToken);
            Check.True(await shared.RunAsync("view", busy, null, cancellationToken) is null, "overlapping reads share the allowance");
            busy.Wait.SetResult();
            Check.True((await first)?.Count == 1 && (await second)?.Count == 1, "reserved reads finish");
            Check.True(await shared.RunAsync("view", busy, null, cancellationToken) is null, "allowance spent");
            using ActionVisit done = approved.Begin("GET /entry/{id}", null, """{"id":12}""")!;
            done.Dispose();
            Check.True(await done.RunAsync("view", busy, null, cancellationToken) is null, "ended request");

            Check.True(!ActionReads.Supported(approved), "an action needing a proof provider cannot start without one");
            ActionRoute entryRoute = source.Routes[0];
            ActionRoute changeRoute = source.Routes[1];
            SiteAddress allAddress = entryRoute.Address with { Path = "/all", Takes = [] };
            RowAction listAction = entryRoute.Actions[0] with { Effect = new ReadMany([.. entryRoute.Address.Gives], 2) };
            RowAction owner = changeRoute.Actions[0] with { RequireAll = [], Allow = new Identified([new Owner()]) };
            Field id = changeRoute.Address.Takes[0];
            Field label = changeRoute.Address.Takes[1];
            ActionRoute add = new(changeRoute.Address with { Path = "/add", Takes = [label] },
                [owner with { Name = "add", Effect = new Create([label], [label]) }]);
            Field[] proposedFields = [label, id with { Name = "space_id" }, new("editable", Field.YesNoKind, 0, 1, false)];
            RowAction submit = owner with { Name = "submit", RequireAll = rename.RequireAll, Effect = new Create(proposedFields, [label]) };
            ActionRoute conditional = new(changeRoute.Address with { Path = "/submit", Takes = proposedFields }, [submit]);
            ActionRoute remove = new(changeRoute.Address with { Path = "/remove", Takes = [id], Gives = [] },
                [owner with { Name = "remove", Effect = new RemoveOne(id) }]);
            Declarations combined = source with { Routes = [new(allAddress, [listAction]), changeRoute, add, conditional, remove] };
            Site mixed = Sample(combined);
            PermissionReview plan = PermissionReview.Proposed(PermissionRules.From(mixed, combined));
            PermissionReview signed = plan with
            {
                ActionReview = person with { For = plan.RulesId },
                PublicReview = person with { For = plan.PublicId },
            };
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(signed, DeclarationJson.Default.PermissionReview), cancellationToken);
            var (actions, errors) = await ApprovedActions.CheckAsync(mixed, new Settings(), folder, notes, TextWriter.Null,
                TimeProvider.System, cancellationToken);
            Check.True(actions is not null && ActionReads.Supported(actions), string.Join(' ', errors));
            const string item = ActionSamples.Result;
            const string candidate = """{"label":"new title","space_id":7,"editable":true}""";
            Check.True(actions!.Begin(conditional.Address.Name, null, candidate) is null, "creating requires a verified caller");
            Check.True(actions.Begin(conditional.Address.Name, verified,
                """{"label":"new title","space_id":7,"editable":true,"owner_id":99}""") is null, "the caller cannot choose an owner");
            foreach (RowProvider provider in Enum.GetValues<RowProvider>())
            {
                var (database, baseline) = CommandSamples.CatalogInputs(actions, provider);
                var check = CommandCatalog.Check(actions, provider, database.ToText(), [baseline], cancellationToken);
                CheckedOperation creation = check.Catalog?.Operations["submit"] ?? throw new InvalidDataException(check.Problem);
                Check.True(creation is { NeedsActor: true, ConditionalCreate: true, MostRows: 1 }, "conditional create metadata");
                Check.True(!check.Catalog!.Operations["add"].ConditionalCreate, "ordinary insert is unchanged");
                Check.SameItems<Source>([Source.Input, Source.Input, Source.Input, Source.Actor], creation.Slots.Select(static slot => slot.From));
                ActionSamples sample = new() { Provider = provider };
                using ActionVisit visit = actions.Begin(conditional.Address.Name, verified, candidate)!;
                Check.SameItems([item], (await visit.RunAsync("submit", sample, null, cancellationToken))!);
                ActionSql statement = sample.Last!;
                Check.SameItems<object>([true, "new title", 7L, 41L], statement.Values);
                Check.DoesNotContain("new title", statement.Text);
                Check.Contains(" where exists (select 1 from ", statement.Text);
                Check.Contains(provider == RowProvider.SqlServer
                    ? "m.[person_id] = r.[owner_id] and m.[space_id] = r.[space_id]) and r.[editable] = 1"
                    : "m.\"person_id\" = $4 and m.\"space_id\" = $3) and $1 = " + (provider == RowProvider.Postgres ? "true" : "1"), statement.Text);
                Check.Contains(provider == RowProvider.SqlServer ? "output inserted.[label] select r.[editable]" : "select $1, $2, $3, $4 where", statement.Text);
                string plain = ActionSql.Describe(submit with { RequireAll = [] }, provider)!.Text;
                Check.Contains(" values (", plain);
                Baseline stale = baseline with
                {
                    LibraryTexts = [.. baseline.LibraryTexts.Select(entry => entry.Written == statement.Text ? entry with { Written = plain } : entry)],
                };
                Check.True(CommandCatalog.Check(actions, provider, database.ToText(), [stale], cancellationToken).Catalog is null,
                    "an unconditional insert review cannot authorize a conditional insert");
            }

            foreach ((string[] rows, int status, string? body) in new (string[], int, string?)[]
            {
                ([], 200, "[]"),
                ([item], 200, "[" + item + "]"),
                ([item, item], 200, "[" + item + "," + item + "]"),
                ([item, item, item], 500, null),
                ([item, "{}"], 500, null),
            })
            {
                ActionSamples store = new() { Rows = rows };
                var result = await new ActionReads(actions!, store).AnswerAsync(allAddress, null, "",
                    new Reply(200, "") { Action = "view" }, cancellationToken);
                Check.Equal(status, result.Refusal?.Status ?? result.Reply!.Status);
                Check.Equal(body, result.Reply?.Body);
                Check.Equal(2L, store.Last!.Limit);
            }

            foreach ((string[] rows, int status) in new (string[], int)[] { ([item], 200), ([], 404), ([item, item], 500) })
            {
                ActionSamples store = new() { Rows = rows };
                var result = await new ActionReads(actions!, store).AnswerAsync(changeRoute.Address, mixed.People[0], ActionSamples.Input,
                    new Reply(200, "") { Action = "rename" }, cancellationToken);
                Check.Equal(status, result.Refusal?.Status ?? result.Reply!.Status);
                Check.True(store.Last is { Changes: true, Actor: 41 }, "only the verified actor changes a record");
            }

            foreach ((ActionRoute changing, string input, string[] rows, int status) in new (ActionRoute, string, string[], int)[]
            {
                (add, item, [item], 200),
                (conditional, candidate, [item], 200),
                (conditional, candidate, [], 404),
                (remove, """{"id":12}""", [], 204),
                (remove, """{"id":12}""", [item], 500),
            })
            {
                ActionSamples sample = new() { Rows = rows };
                var result = await new ActionReads(actions!, sample).AnswerAsync(changing.Address, mixed.People[0], input,
                    new Reply(200, "") { Action = changing.Actions[0].Name }, cancellationToken);
                Check.Equal(status, result.Refusal?.Status ?? result.Reply!.Status);
                Check.True(sample.Last is { Changes: true, Actor: 41 }, "verified caller only");
                Check.True(sample.Last!.Values[^1] is 41L, "actor is supplied by the front");
            }

            Field amount = new("amount", Field.NumberKind, -100, 500, true);
            Field total = new("total", Field.NumberKind, -2000, 2000, true);
            SiteAddress totals = allAddress with { Path = "/totals", Gives = [total] };
            RowAction count = rename with { Name = "count", Effect = new CountRows(total) };
            RowAction sum = rename with { Name = "sum", Effect = new Sum(amount, total) };
            Declarations numbers = source with { Routes = [new(totals, [count, sum])] };
            Site counting = Sample(numbers);
            var pending = await ApprovedActions.CheckAsync(counting, new Settings(), folder, notes, TextWriter.Null, TimeProvider.System, cancellationToken);
            Check.True(pending.Approved is null, "other action approvals do not authorize totals");
            Check.Contains("Count all matching records", notes.ToString());
            Check.Contains("Sum amount (personal)", notes.ToString());
            PermissionReview totalsPlan = PermissionReview.Proposed(PermissionRules.From(counting, numbers));
            PermissionReview totalsSigned = totalsPlan with
            {
                ActionReview = person with { For = totalsPlan.RulesId },
                PublicReview = person with { For = totalsPlan.PublicId },
            };
            foreach (Effect different in new Effect[] { new CountRows(total), new Sum(amount with { Name = "other" }, total) })
            {
                Declarations revised = numbers with { Routes = [new(totals, [count, sum with { Effect = different }])] };
                PermissionReview other = PermissionReview.Proposed(PermissionRules.From(counting, revised));
                Check.Contains("permissions changed", other.Problem(totalsSigned, DateTimeOffset.UtcNow)!);
            }

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(totalsSigned, DeclarationJson.Default.PermissionReview), cancellationToken);
            ApprovedActions totalsApproved = (await ApprovedActions.CheckAsync(counting, new Settings(), folder, notes,
                TextWriter.Null, TimeProvider.System, cancellationToken)).Approved!;
            Check.True(ActionReads.Supported(totalsApproved), "reviewed totals can answer reads");
            const string zero = """{"total":0}""";
            foreach (RowProvider provider in Enum.GetValues<RowProvider>())
            {
                var (database, baseline) = CommandSamples.CatalogInputs(totalsApproved, provider);
                var setup = CommandCatalog.Check(totalsApproved, provider, database.ToText(), [baseline], cancellationToken);
                CommandCatalog catalog = setup.Catalog ?? throw new InvalidDataException(setup.Problem);
                ActionSamples store = new() { Provider = provider, Rows = [zero] };
                using ActionVisit anonymous = totalsApproved.Begin(totals.Name, null, "")!;
                Check.True(await anonymous.RunAsync("count", store, null, cancellationToken) is null && store.Last is null, "membership needs a verified person");
                using ActionVisit visit = totalsApproved.Begin(totals.Name, verified, "")!;
                foreach (string name in new[] { "count", "sum" })
                {
                    Check.SameItems([zero], (await visit.RunAsync(name, store, null, cancellationToken))!);
                    ActionSql sql = store.Last!;
                    Check.Equal(1L, sql.Limit);
                    Check.Contains(provider == RowProvider.SqlServer ? "count_big(*)" : "count(*)", sql.Text);
                    Check.Contains("membership", sql.Text);
                    Check.Contains("editable", sql.Text);
                    Check.Contains("owner_id", sql.Text);
                    Check.Contains(" or exists", sql.Text);
                    Check.DoesNotContain(" limit ", sql.Text);
                    Check.DoesNotContain(" top ", sql.Text);
                    Check.True(sql.Values.SequenceEqual(name == "count" ? [41L, 41L, 41L] : [-100L, 500L, 41L, 41L, 41L]), "only approved bounds and verified actor");
                    CheckedOperation operation = catalog.Operations[name];
                    Check.True(operation is { MostRows: 1, NeedsActor: true, Changes: false }, "single reviewed total");
                    if (name == "sum")
                    {
                        Check.Contains("sum(", sql.Text);
                        Check.Contains("amount", sql.Text);
                        Check.True(operation.Slots[0].Read(JsonElement.Parse("-101"), 41, 1) is null, "fixed minimum");
                        Check.True(operation.Slots[1].Read(JsonElement.Parse("501"), 41, 1) is null, "fixed maximum");
                    }
                }

                Check.True(await visit.RunAsync("count", store, null, cancellationToken) is null, "each total spent one row");
            }

            foreach ((string name, string[] rows, int status) in new (string, string[], int)[]
            {
                ("count", [zero], 200),
                ("sum", ["""{"total":-12}"""], 200),
                ("sum", ["""{"total":2001}"""], 500),
                ("sum", ["""{"total":1.5}"""], 500),
                ("sum", ["""{"total":null}"""], 500),
                ("sum", ["""{"total":1,"amount":1}"""], 500),
                ("count", [], 500),
                ("count", [zero, zero], 500),
            })
            {
                ActionSamples store = new() { Rows = rows };
                var result = await new ActionReads(totalsApproved, store).AnswerAsync(totals, verified, "", new Reply(200, "") { Action = name }, cancellationToken);
                Check.Equal(status, result.Refusal?.Status ?? result.Reply!.Status);
                Check.Equal(status == 200 ? rows[0] : null, result.Reply?.Body);
            }

            Declarations reads = source with { Routes = [source.Routes[0]] };
            Site reading = Sample(reads);
            PermissionReview proposed = PermissionReview.Proposed(PermissionRules.From(reading, reads));
            PermissionReview saved = proposed with
            {
                ActionReview = person with { For = proposed.RulesId },
                PublicReview = person with { For = proposed.PublicId },
            };
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(saved, DeclarationJson.Default.PermissionReview), cancellationToken);
            ApprovedActions allowed = (await ApprovedActions.CheckAsync(reading, new Settings(), folder, notes,
                TextWriter.Null, TimeProvider.System, cancellationToken)).Approved!;
            foreach ((StoredField[] selected, bool matches) in new (StoredField[], bool)[]
            {
                ([new("entry", "label")], true),
                ([new("entry", "LABEL")], false),
                ([new("entry", "id")], false),
                ([new("entry", "published")], false),
                ([new("entry", "label"), new("entry", "missing")], false),
                ([new("entry", "label"), new("entry", "LABEL")], false),
                ([new("entry.label", "label")], false),
                ([], false),
            })
            {
                Check.Equal(matches, FieldProtection.Select(selected) is { } names && FieldProtection.Fits(names, allowed.Actions));
            }

            StartOrder order = start with { Site = reading };
            Check.True((await AddressBook.StartAsync(order, new Settings(), cancellationToken)).Book.Reads is null, "no data channel");
            await foreach ((ReviewedReadHost host, bool starts) in CommandSamples.HostsAsync(allowed, reading, folder, cancellationToken))
            {
                var ready = await AddressBook.StartAsync(order, new Settings(), host.OpenAsync, cancellationToken);
                Check.Equal(starts, ready.Problems.Count == 0);
                Check.Equal(starts, ready.Book.Reads?.Handles(DeclarationRows.View) == true);
                Check.Equal(starts, ready.Book.Names.Contains(DeclarationRows.View.Name));
            }

            Reply named = new(200, "") { Action = "view" };
            foreach ((Reply answer, string[] rows, int status, bool called) in new (Reply, string[], int, bool)[]
            {
                (named, [ActionSamples.Result], 200, true),
                (named, [], 404, true),
                (named, [ActionSamples.Result, ActionSamples.Result], 500, true),
                (named, ["""{"label":"x","extra":1}"""], 500, true),
                (new(200, ActionSamples.Result), [], 500, false),
                (named with { Body = ActionSamples.Result }, [], 500, false),
                (named with { Status = 201 }, [], 500, false),
                (named with { Action = "rename" }, [], 500, false),
                (named with { Action = "" }, [], 500, false),
            })
            {
                ActionSamples stub = new() { Rows = rows };
                var result = await new ActionReads(allowed, stub).AnswerAsync(DeclarationRows.View, null, """{"id":12}""", answer, cancellationToken);
                Check.Equal(status, result.Refusal?.Status ?? result.Reply!.Status);
                Check.Equal(called, stub.Last is not null);
                Check.Equal(status == 200 ? ActionSamples.Result : null, result.Reply?.Body);
            }
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static IReadOnlyList<string> Problems(SiteAddress[] addresses) => AddressBook.Read(new Site(0, addresses, []), new Settings()).Problems;
}
