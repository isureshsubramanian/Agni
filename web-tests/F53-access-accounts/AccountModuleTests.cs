using Agni.TestRunner;

namespace Agni.Web.Tests.Accounts;

internal static class AccountModuleTests
{
    [Test]
    private static async Task A_program_of_two_files_keeps_its_messages_and_its_person_apart(CancellationToken cancellationToken)
    {
        string main = "use letters\n\n" + AccountsKit.Changed(AccountsKit.Sample("club"),
            ("    return \"{user.id} {user.email} staff={user.has(Staff)} manager={user.has(Manager)}\"", "    return letters.greeting(user)"));
        await using ClubSite site = await ClubSite.StartAsync("modules", cancellationToken, main, ("letters.agni", AccountsKit.Sample("letters"))).ConfigureAwait(false);
        Person boss = await site.FirstManagerAsync(cancellationToken).ConfigureAwait(false);
        Person member = await site.InvitedAsync(boss, "member@example.com", "Member", cancellationToken).ConfigureAwait(false);
        (string Name, Person Who, string Path, string Holds)[] rows =
        [
            ("a function of another file reads the person", member, "/whoami", "Dear member@example.com"),
            ("a route function named like the message function still answers", member, "/letters?text=hello", "letter hello"),
        ];
        foreach ((string name, Person who, string path, string holds) in rows)
        {
            Reply reply = await who.Visitor.GetAsync(path, cancellationToken).ConfigureAwait(false);
            Check.Equal(200, reply.Status, name + ": " + reply);
            Check.True(reply.Body.Contains(holds, StringComparison.Ordinal), name + ": " + reply);
        }
    }
}
