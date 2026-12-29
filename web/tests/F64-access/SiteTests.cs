using System.Text.Json;
using Agni.TestRunner;
using AgniWeb.Front;

namespace AgniWeb.Tests.Access;

internal static class SiteTests
{
    private static SiteAddress Good => new("GET", "/one", "everybody", [], [new("title", "text", 0, 10, false)], 0);

    private static SiteAddress Change => new("POST", "/two", "signed-in", [new("title", "text", 1, 10, false)], [], 100);

    [Test]
    private static Task Every_mistake_in_a_site_is_named(CancellationToken cancellationToken)
    {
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
    }

    private static IReadOnlyList<string> Problems(SiteAddress[] addresses) => AddressBook.Read(new Site(0, addresses, []), new Settings()).Problems;
}
