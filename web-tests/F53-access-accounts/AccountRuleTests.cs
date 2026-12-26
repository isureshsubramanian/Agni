using Agni.Diagnostics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.Accounts;

internal static class AccountRuleTests
{
    private const string Line = "accounts access Manager sign_up open\n";

    private const string Marker = "on account_message\n";

    private const string Body = "async fn send_message(message: AccountMessage, db: Database) -> Result<Nothing, SendError> {\n";

    private const string WhoAmI = "fn whoami(user: User) -> Text {";

    [Test]
    private static async Task The_guide_program_compiles_and_names_every_address(CancellationToken cancellationToken)
    {
        string guide = (await File.ReadAllTextAsync(Path.Combine(FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!, "skills", "agni", "WEB-ACCOUNTS.md"), cancellationToken).ConfigureAwait(false)).ReplaceLineEndings("\n");
        int start = guide.IndexOf("\n## Sign in: the accounts line\n", StringComparison.Ordinal);
        string section = guide[start..guide.IndexOf("\n## ", start + 1, StringComparison.Ordinal)];
        string[] Blocks(string kind) => [.. section.Split("```" + kind + "\n").Skip(1).Select(static block => block[..block.IndexOf("```", StringComparison.Ordinal)])];
        string toml = Blocks("toml").Single();
        Check.Equal(1, Blocks("agni").Length, "programs of the section");
        foreach (string program in Blocks("agni"))
        {
            Check.Equal(program, Formatter.FormatText(program).Text, "layout");
            await using AccountsKit kit = await AccountsKit.OpenAsync("guide", program, tables: true, cancellationToken, toml).ConfigureAwait(false);
            await kit.CompileAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (string address in Agni.Web.Access.AccountDoor.Addresses)
        {
            Check.True(section.Contains(" " + address + "`", StringComparison.Ordinal) || section.Contains(" " + address + "?", StringComparison.Ordinal), "the guide lists " + address);
        }
    }

    [Test]
    private static async Task Each_wrong_accounts_program_names_its_mistake(CancellationToken cancellationToken)
    {
        string club = AccountsKit.Sample("club");
        await using AccountsKit kit = await AccountsKit.OpenAsync("rules", club, tables: true, cancellationToken).ConfigureAwait(false);
        string described = await kit.DescribeAsync(cancellationToken).ConfigureAwait(false);
        Check.True(described.Length == 0, described);
        (string Name, string Source, string Toml, string Code, string Says)[] rows =
        [
            ("the sample compiles", club, AccountsKit.Toml, string.Empty, string.Empty),
            ("a broken accounts line", AccountsKit.Changed(club, (Line, "accounts access Manager sign_up maybe\n")), AccountsKit.Toml, "AGNI3990", "invited"),
            ("an accounts line in a program without [web]", club, AccountsKit.Toml.Replace("[web]\n", string.Empty, StringComparison.Ordinal), "AGNI3991", "[web]"),
            ("two accounts lines", AccountsKit.Changed(club, (Line, Line + Line)), AccountsKit.Toml, "AGNI3992", "keep one"),
            ("a manager that is no role", AccountsKit.Changed(club, (Line, "accounts access Down sign_up open\n")), AccountsKit.Toml, "AGNI3993", "Role"),
            ("routes without an accounts line", AccountsKit.Changed(club, (Line, string.Empty), (Marker, string.Empty)), AccountsKit.Toml, "AGNI3994", "accounts access Member sign_up invited"),
            ("a route for a key without an accounts line", Agni.Web.Tests.Routes.RouteCode.Intent + "get \"/feed\" access key Feed\nfn feed() -> Text {\n    return \"x\"\n}\n\nchoice Program {\n    Feed\n}\n\nasync fn main() {\n    await serve()\n}\n", AccountsKit.Toml, "AGNI3994", "Nobody can make a key for this program"),
            ("serve without the database", AccountsKit.Changed(club, ("await serve(db)", "await serve()")), AccountsKit.Toml, "AGNI3995", "serve(db)"),
            ("needs device on the accounts line", AccountsKit.Changed(club, (Line, "accounts access Manager sign_up open needs device\n")), AccountsKit.Toml, "AGNI3996", "not available yet"),
            ("needs device on a route", AccountsKit.Changed(club, ("access Manager needs fresh", "access Manager needs device")), AccountsKit.Toml, "AGNI3996", "not available yet"),
            ("User on a public route", AccountsKit.Changed(club, ("fn open_page() -> Text", "fn open_page(user: User) -> Text")), AccountsKit.Toml, "AGNI3997", "public"),
            ("no message function", AccountsKit.Changed(club, (Marker, string.Empty)), AccountsKit.Toml, "AGNI3998", "on account_message"),
            ("the message line above no function", AccountsKit.Changed(club, (Marker, Marker + "record Stray {\n    a: Int\n}\n\n")), AccountsKit.Toml, "AGNI3999", "account_message"),
            ("a role of another choice on a static line", club + "\nstatic \"plans\" at \"/plans\" access Down\n", AccountsKit.Toml, "AGNI3884", "Role"),
            ("files for signed-in people compile", club + "\nstatic \"members\" at \"/members\" access signed_in\n", AccountsKit.Toml, string.Empty, string.Empty),
            ("the code in a text", AccountsKit.Changed(club, ("message.subject, message.text", "message.subject, \"{message.text}\"")), AccountsKit.Toml, "AGNI3820", "Secret"),
            ("the code in a print", AccountsKit.Changed(club, (Body, Body + "    print(message.text)\n")), AccountsKit.Toml, "AGNI3820", "Secret"),
            ("the whole message in a print", AccountsKit.Changed(club, (Body, Body + "    print(message)\n")), AccountsKit.Toml, "AGNI3820", "Secret"),
            ("the code in the log", AccountsKit.Changed(club, (Body, Body + "    log(\"Sending\", text: message.text)\n")), AccountsKit.Toml, "AGNI3899", "Secret"),
            ("the code as a Text", AccountsKit.Changed(club, (Body, Body + "    let plain: Text = message.text\n")), AccountsKit.Toml, "AGNI3820", "Secret"),
            ("the code as JSON", AccountsKit.Changed(club, (Body, Body + "    let plain = to_json(message)\n")), AccountsKit.Toml, "AGNI3820", "Secret"),
            ("the code in an answer", AccountsKit.Changed(club, ("fn open_page() -> Text {\n    return \"open\"", "fn open_page(message: AccountMessage) -> AccountMessage {\n    return message"), ("get \"/open\"", "post \"/open\"")), AccountsKit.Toml, "AGNI3935", "Secret"),
            ("has with a case that is no role", AccountsKit.Changed(club, ("staff={user.has(Staff)}", "staff={user.has(Down)}")), AccountsKit.Toml, "AGNI3940", "Role"),
            ("a User made by hand", AccountsKit.Changed(club, (WhoAmI, WhoAmI + "\n    let other: User = User(id: 1, email: user.email, roles: Set([\"Manager\"]))")), AccountsKit.Toml, "AGNI3950", "never makes one"),
            ("a User read from a text", AccountsKit.Changed(club, ("return \"staff\"", "let read: Result<User, JsonError> = from_json(\"x\")\n    return \"staff\"")), AccountsKit.Toml, "AGNI3950", "never makes one"),
            ("a changed User", AccountsKit.Changed(club, (WhoAmI, WhoAmI + "\n    var other: User = user\n    other.id = 7")), AccountsKit.Toml, "AGNI3950", "only read"),
            ("a message from a visitor's body", AccountsKit.Changed(club, ("fn staff_page() -> Text", "fn staff_page(message: AccountMessage) -> Text"), ("get \"/staff\"", "post \"/staff\"")), AccountsKit.Toml, "AGNI3950", "visitor"),
            ("a User made in a test", club + "\ntest \"a made user\" {\n    let read: Result<User, JsonError> = from_json(\"x\")\n    match read {\n        Ok(made) => assert made.id == 1\n        Err(problem) => assert true\n    }\n}\n", AccountsKit.Toml, string.Empty, string.Empty),
        ];
        foreach ((string name, string source, string toml, string code, string says) in rows)
        {
            await File.WriteAllTextAsync(kit.Main, source, cancellationToken).ConfigureAwait(false);
            await File.WriteAllTextAsync(Path.Combine(kit.Folder, "agni.toml"), toml, cancellationToken).ConfigureAwait(false);
            Diagnostic[] errors = [.. (await kit.CheckAsync(cancellationToken).ConfigureAwait(false)).Where(static found => found.Severity == Severity.Error)];
            string shown = DiagnosticText.Format(errors);
            if (code.Length == 0)
            {
                Check.True(errors.Length == 0, name + ": " + shown);
                continue;
            }

            Diagnostic? mine = errors.FirstOrDefault(found => found.Code == code);
            Check.True(mine is not null, name + ": expected " + code + " in " + shown);
            Check.True(mine!.Message.Contains(says, StringComparison.Ordinal), name + ": the message says " + says + ": " + mine.Message);
        }
    }
}
