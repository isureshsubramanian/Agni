using Agni.TestRunner;

namespace Agni.Web.Tests.Accounts;

internal static class AccountEndingTests
{
    [Test]
    private static async Task Ending_a_session_ends_its_running_requests_and_a_role_change_waits_for_the_next(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("ending", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person staff = await site.InvitedAsync(boss, "staff@example.com", "Staff", cancellationToken).ConfigureAwait(false);
        long staffNumber = await site.CountAsync("select person_number from agni_people where account_name = 'staff@example.com'", cancellationToken).ConfigureAwait(false);
        async Task<Visitor> SecondAsync()
        {
            var second = new Person(staff.Email, site.Visitor(), staff.Codes);
            Reply signedIn = await ClubSite.SignInAsync(second, cancellationToken).ConfigureAwait(false);
            Check.Equal(200, signedIn.Status, signedIn.ToString());
            return second.Visitor;
        }

        (string Name, Func<Visitor, Task<Reply>> End, int Running, int Next)[] rows =
        [
            ("signing out", visitor => visitor.PostAsync("/account/sign-out", "{}", cancellationToken), 401, 401),
            ("signing out everywhere from another session", async _ => await (await SecondAsync().ConfigureAwait(false)).PostAsync("/account/sign-out-everywhere", "{}", cancellationToken).ConfigureAwait(false), 401, 401),
            ("changing the password in another session", async _ => await (await SecondAsync().ConfigureAwait(false)).PostAsync("/account/password",
                Visitor.Json(("password", ClubSite.Password), ("new_password", ClubSite.Password + " 2")), cancellationToken).ConfigureAwait(false), 401, 401),
            ("closing the account", _ => boss.Visitor.PostAsync("/account/people/close", Visitor.Json(("person", staffNumber)), cancellationToken), 401, 401),
            ("taking the role away", _ => boss.Visitor.PostAsync("/account/people/take-role", Visitor.Json(("person", staffNumber), ("role", "Staff")), cancellationToken), 200, 403),
        ];
        string password = ClubSite.Password;
        foreach ((string name, Func<Visitor, Task<Reply>> end, int running, int next) in rows)
        {
            Visitor visitor = (await SignedInAsync(site, boss, staff, staffNumber, password, cancellationToken).ConfigureAwait(false)).Visitor;
            if (name.StartsWith("changing", StringComparison.Ordinal))
            {
                password = ClubSite.Password + " 2";
            }

            Task<Reply> slow = visitor.GetAsync("/slow", cancellationToken);
            await Task.Delay(700, cancellationToken).ConfigureAwait(false);
            Reply ended = await end(visitor).ConfigureAwait(false);
            Check.True(ended.Status is 204, name + ": " + ended);
            Reply answer = await slow.ConfigureAwait(false);
            Check.Equal(running, answer.Status, name + ", the running request: " + answer);
            Reply after = await visitor.GetAsync("/staff", cancellationToken).ConfigureAwait(false);
            Check.Equal(next, after.Status, name + ", the next request: " + after);
        }

        Check.True(!site.Kit.LogText.Contains("unexpectedFailure", StringComparison.Ordinal), "a request ended on purpose is no unexpected failure: " + site.Kit.LogText);
        (string Name, string Path)[] late = [("a closed manager", "/account/people/close"), ("a manager without sessions", "/account/people/end-sessions")];
        foreach ((string name, string path) in late)
        {
            Person manager = await SignedInAsync(site, boss, staff, staffNumber, password, cancellationToken).ConfigureAwait(false);
            await boss.Visitor.PostAsync("/account/people/give-role", Visitor.Json(("person", staffNumber), ("role", "Manager")), cancellationToken).ConfigureAwait(false);
            using var body = new HeldBody(Visitor.Json(("email", name.Replace(' ', '.') + "@example.com"), ("role", "Manager")));
            Task<Reply> held = manager.Visitor.PostAsync("/account/people/invite", body, cancellationToken);
            await body.Started.WaitAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            Reply ended = await boss.Visitor.PostAsync(path, Visitor.Json(("person", staffNumber)), cancellationToken).ConfigureAwait(false);
            Check.Equal(204, ended.Status, name + ": " + ended);
            body.Finish();
            Reply answer = await held.ConfigureAwait(false);
            Check.Equal(401, answer.Status, name + " cannot finish a request whose body came late: " + answer);
        }
    }

    private static async Task<Person> SignedInAsync(ClubSite site, Person boss, Person staff, long staffNumber, string password, CancellationToken cancellationToken)
    {
        await boss.Visitor.PostAsync("/account/people/reopen", Visitor.Json(("person", staffNumber)), cancellationToken).ConfigureAwait(false);
        await boss.Visitor.PostAsync("/account/people/give-role", Visitor.Json(("person", staffNumber), ("role", "Staff")), cancellationToken).ConfigureAwait(false);
        var person = new Person(staff.Email, site.Visitor(), staff.Codes);
        Reply signedIn = await ClubSite.SignInAsync(person, cancellationToken, password).ConfigureAwait(false);
        Check.Equal(200, signedIn.Status, "signed in: " + signedIn);
        if (staff.Codes.Count < 4)
        {
            Reply fresh = await person.Visitor.PostAsync("/account/recovery-codes", Visitor.Json(("password", password), ("code", staff.Codes.Dequeue())), cancellationToken).ConfigureAwait(false);
            Check.Equal(200, fresh.Status, "new recovery codes: " + fresh);
            staff.Codes.Clear();
            foreach (string code in fresh.Texts("recovery_codes"))
            {
                staff.Codes.Enqueue(code);
            }
        }

        return person;
    }

    [Test]
    private static async Task A_message_that_is_not_sent_is_logged_without_its_code(CancellationToken cancellationToken)
    {
        await using ClubSite site = await ClubSite.StartAsync("message", cancellationToken).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Reply invited = await boss.Visitor.PostAsync("/account/people/invite", Visitor.Json(("email", "down@example.com")), cancellationToken).ConfigureAwait(false);
        Check.Equal(202, invited.Status, "the answer does not wait for the message: " + invited);
        for (int tries = 0; tries < 200 && !site.Kit.LogText.Contains("account message not sent", StringComparison.Ordinal); tries++)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        string line = site.Kit.LogText.Split('\n').FirstOrDefault(static line => line.Contains("account message not sent", StringComparison.Ordinal)) ?? string.Empty;
        Check.True(line.Contains("invitation", StringComparison.Ordinal), "the failure names the kind: " + site.Kit.LogText);
        Check.True(!line.Contains("down@example.com", StringComparison.Ordinal) && !System.Text.RegularExpressions.Regex.IsMatch(line, "[0-9A-F]{64}"), "no address and no code: " + line);
        Check.Equal(0L, await site.CountAsync("select count(*) from outbox where to_address = 'down@example.com'", cancellationToken).ConfigureAwait(false), "nothing was kept");

        using var hold = new ManualResetEventSlim();
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var work = new Agni.Web.Access.AccountWork((message, _) =>
        {
            if (message.To == "stuck@example.com")
            {
                started.SetResult();
                hold.Wait(cancellationToken);
            }
            else
            {
                sent.SetResult();
            }

            return Task.FromResult(true);
        }, new QuietLog(), TimeProvider.System, TimeSpan.FromMilliseconds(300));
        try
        {
            work.Post(new Agni.Web.Access.OutgoingMessage("reset", "stuck@example.com", "s", "t"));
            work.Post(new Agni.Web.Access.OutgoingMessage("reset", "next@example.com", "s", "t"));
            await started.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
            await work.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            hold.Set();
        }

        await Strangers_do_not_crowd_out_other_messages(cancellationToken).ConfigureAwait(false);
    }

    private static async Task Strangers_do_not_crowd_out_other_messages(CancellationToken cancellationToken)
    {
        var open = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var warned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var invited = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int fromCrowd = 0;
        int fromNeighbour = 0;
        var work = new Agni.Web.Access.AccountWork((_, _) =>
        {
            warned.SetResult();
            return Task.FromResult(true);
        }, new QuietLog(), TimeProvider.System);
        await using (work.ConfigureAwait(false))
        {
            for (int at = 0; at < 1100; at++)
            {
                work.PostSignUp(System.Net.IPAddress.Parse("203.0.113.1"), async token =>
                {
                    await open.Task.WaitAsync(token).ConfigureAwait(false);
                    Interlocked.Increment(ref fromCrowd);
                });
            }

            work.PostSignUp(System.Net.IPAddress.Parse("203.0.113.2"), _ =>
            {
                Interlocked.Increment(ref fromNeighbour);
                return Task.CompletedTask;
            });
            work.Post(new Agni.Web.Access.OutgoingMessage("warning", "boss@example.com", "s", "t"));
            work.Post(Agni.Web.Access.AccountRoom.Invitations, _ =>
            {
                invited.SetResult();
                return Task.CompletedTask;
            });
            try
            {
                await warned.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
                await invited.Task.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                open.SetResult();
            }
        }

        Check.Equal(100, fromCrowd, "one network has at most 100 sign-ups waiting");
        Check.Equal(1, fromNeighbour, "a neighbour still gets a place");
    }
}
