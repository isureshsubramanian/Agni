using System.Globalization;
using System.Text.Json;
using Agni.TestRunner;
using AgniWatch;
using AgniWatch.Addresses;
using AgniWeb.Front;

namespace AgniWeb.Tests.Addresses;

internal static class AddressTests
{
    private static ListedField ListedTitle => new("title", ListedField.TextKind, 1, 100, true);

    private static Field Title => new("title", Field.TextKind, 1, 100, true);

    [Test]
    private static async Task Startup_lists_addresses_without_visitor_data(CancellationToken cancellationToken)
    {
        using Place place = new();
        Site sample = WebSite.Usual with
        {
            Addresses = [.. WebSite.Usual.Addresses.Select(static address =>
                address.Path == "/echo" ? address with { Takes = [Title] } : address), Access.DeclarationRows.View],
            People = [new("sample-person", ["staff"])],
        };
        const int port = 5180;
        string logs = Path.Combine(place.Folder, "reviews"), live = Path.Combine(logs, "live"), path = Path.Combine(live, "addresses.json");
        LogFile.MakeFolder(logs);
        using StringWriter screen = new(CultureInfo.InvariantCulture);
        await AddressNotice.WriteAsync(new(sample, "", place.Folder, "", []), new Settings { LogFolder = "reviews" }, port, screen, cancellationToken);
        Check.Equal("", screen.ToString());
        string content = await File.ReadAllTextAsync(path, cancellationToken);
        using JsonDocument written = JsonDocument.Parse(content);
        Check.Equal(port, written.RootElement.GetProperty("port").GetInt32());
        Check.Equal(place.Folder, written.RootElement.GetProperty("folder").GetString());
        Check.Equal(sample.Addresses.Count + 1, written.RootElement.GetProperty("addresses").GetArrayLength());
        Check.DoesNotContain("\"people\"", content);
        Check.DoesNotContain("sample-person", content);

        if (!OperatingSystem.IsWindows())
        {
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));
            Check.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(live));
        }

        foreach ((string[] flags, string[] expected) in new (string[], string[])[]
        {
            ([], ["6 of 8 addresses are open to everybody.", "/entry/{id}", "GET", "/health", "healthy (yes-no)", "every signed-in person", "role staff", "title (text, 1 to 100) [personal]", "10000"]),
            (["--json"], ["\"openToEverybody\": 6", "/entry/{id}", "\"path\": \"/health\"", "\"access\": \"signed-in\"", "\"personal\": true", "\"mostBytes\": 10000"]),
        })
        {
            (int code, string text) = await AskAsync(logs, cancellationToken, flags);
            Check.Equal(0, code, text);
            foreach (string part in expected)
            {
                Check.Contains(part, text);
            }

            Check.True(text.IndexOf("/hello", StringComparison.Ordinal) < text.IndexOf("/staff", StringComparison.Ordinal), "public addresses come first");
            Check.DoesNotContain(place.Folder, text);
        }
    }

    [Test]
    private static async Task A_list_that_cannot_be_written_gets_one_warning(CancellationToken cancellationToken)
    {
        using Place place = new();
        string logs = Path.Combine(place.Folder, "logs");
        LogFile.MakeFolder(logs);
        Site full = new(0, [.. Enumerable.Range(0, AddressFiles.MostAddresses).Select(static at => new SiteAddress("GET", "/a" + at.ToString(CultureInfo.InvariantCulture), SiteAddress.Everybody, [], [], 0))], []);
        string live = Path.Combine(logs, "live");
        foreach ((Site site, bool block) in new[] { (full, false), (WebSite.Usual, true) })
        {
            if (block)
            {
                await File.WriteAllTextAsync(live, "", cancellationToken);
            }

            using StringWriter screen = new(CultureInfo.InvariantCulture);
            await AddressNotice.WriteAsync(new(site, "", place.Folder, "", []), new Settings(), 5180, screen, cancellationToken);
            string line = screen.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Single();
            Check.Contains("The website goes on, but could not write its address list.", line);
            Check.DoesNotContain(place.Folder, line);
            Check.True(!File.Exists(Path.Combine(live, "addresses.json")), "no incomplete list is written");
        }
    }

    [Test]
    private static async Task Changes_show_opening_first_and_ignore_field_order(CancellationToken cancellationToken)
    {
        using Place place = new();
        ListedAddress form = new("POST", "/form", "editor", [ListedTitle], [ListedTitle], 500);
        ListedField count = new("count", ListedField.NumberKind, -1, 5, false);
        ListedAddress same = form with { Path = "/same", Takes = [ListedTitle, count] };
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(
            Get("/gone"), Get("/closed"), Get("/opened", ListedAddress.SignedIn), Get("/role", "editor"), form, same), cancellationToken), "the snapshot was written");
        string older = Path.Combine(place.Folder, "older copy.json");
        File.Move(place.Path, older);
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(
            Get("/new"), Get("/closed", ListedAddress.SignedIn), Get("/opened"), Get("/role", "owner"),
            form with { Takes = [ListedTitle with { Personal = false }], Gives = [ListedTitle with { Personal = false }, count], MostBytes = 600 },
            same with { Takes = [count, ListedTitle] }), cancellationToken), "the snapshot was written");
        foreach (string[] flags in new string[][] { [], ["--json"] })
        {
            (int code, string text) = await AskAsync(place.Folder, cancellationToken, ["--since", older, .. flags]);
            Check.Equal(0, code, text);
            foreach (string part in new[] { "New", "Gone", "Now open to more people", "Now open to fewer people", "Now open to a different role", "Takes in another form: title.", "Gives now also: count.", "No longer marked personal: title.", "Larger limit, from 500 to 600 bytes" })
            {
                Check.Contains(part, text);
            }

            Check.DoesNotContain("/same", text);
            Check.True(text.IndexOf("/opened", StringComparison.Ordinal) < text.IndexOf("/closed", StringComparison.Ordinal), "widened access comes before narrowed access");
        }

        Check.Equal((0, "No address changes.\n"), await AskAsync(place.Folder, cancellationToken, "--since", place.Path));
        foreach (string[] flags in new string[][] { ["--since"], ["--since", "--json"], ["--since", older, "--since", older] })
        {
            (int code, string text) = await AskAsync(place.Folder, cancellationToken, flags);
            Check.Equal(2, code, text);
            Check.Contains("Use agniwatch addresses", text);
        }
    }

    [Test]
    private static async Task Damaged_or_foreign_lists_are_refused(CancellationToken cancellationToken)
    {
        using Place place = new();
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello") with { Gives = [ListedTitle] }), cancellationToken), "the snapshot was written");
        string valid = await File.ReadAllTextAsync(place.Path, cancellationToken);
        string address = valid[(valid.IndexOf("[{", StringComparison.Ordinal) + 1)..^2];
        foreach (string content in new[]
        {
            "{", "{}", "null", """{"time":"today"}""", valid.Replace("\"port\":5180", "\"port\":0", StringComparison.Ordinal),
            valid.Replace("\"port\":5180", "\"port\":5180,\"port\":5181", StringComparison.Ordinal),
            valid.Replace("\"takes\":[]", "\"takes\":[null]", StringComparison.Ordinal),
            valid.Replace("\"takes\":[]", "\"token\":\"hidden\",\"takes\":[]", StringComparison.Ordinal),
            valid.Replace(",\"personal\":true", "", StringComparison.Ordinal),
            valid.Replace("\"mostBytes\":0", "\"mostBytes\":-1", StringComparison.Ordinal),
            valid.Replace(address, address + "," + address, StringComparison.Ordinal),
        })
        {
            await File.WriteAllTextAsync(place.Path, content, cancellationToken);
            (int code, string text) = await AskAsync(place.Folder, cancellationToken);
            Check.Equal(3, code, content);
            Check.Contains("damaged or is not an address list", text);
            Check.DoesNotContain("hidden", text);
        }

        string older = Path.Combine(place.Folder, "older.json");
        File.Move(place.Path, older);
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello")), cancellationToken), "the snapshot was written");
        (int damaged, string message) = await AskAsync(place.Folder, cancellationToken, "--since", older);
        Check.Equal(3, damaged, message);
        Check.Contains("The older address list is damaged", message);

        File.Move(place.Path, older, overwrite: true);
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello")) with { Folder = Path.Combine(place.Folder, "another") }, cancellationToken), "the snapshot was written");
        (int foreign, string wrong) = await AskAsync(place.Folder, cancellationToken, "--since", older);
        Check.Equal(3, foreign, wrong);
        Check.Contains("another start folder", wrong);
    }

    [Test]
    private static async Task Hostile_text_never_reaches_the_screen(CancellationToken cancellationToken)
    {
        using Place place = new();
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello", "editor")), cancellationToken), "the snapshot was written");
        string valid = await File.ReadAllTextAsync(place.Path, cancellationToken);
        foreach ((string target, string value) in new[]
        {
            ("editor", """editor\u001b[2J"""), ("editor", """editor\u202eabc"""), ("/hello", """/hello\u0007"""),
        })
        {
            await File.WriteAllTextAsync(place.Path, valid.Replace(target, value, StringComparison.Ordinal), cancellationToken);
            foreach (string[] flags in new string[][] { [], ["--json"] })
            {
                (int code, string text) = await AskAsync(place.Folder, cancellationToken, flags);
                Check.Equal(3, code, text);
                Check.True(!text.Any(static letter => char.IsControl(letter) && letter is not ('\r' or '\n') || letter == '\u202e'), "terminal controls are not printed");
                Check.DoesNotContain("editor", text);
            }
        }

        (int missing, string error) = await AskAsync(Path.Combine(place.Folder, "absent\u001b[2J"), cancellationToken);
        Check.Equal(3, missing, error);
        Check.Contains("is missing", error);
        Check.DoesNotContain("\u001b", error);
    }

    [Test]
    private static async Task The_reader_limits_the_file_and_the_number_of_addresses(CancellationToken cancellationToken)
    {
        using Place place = new();
        ListedAddress[] limit = [.. Enumerable.Range(0, 1_001).Select(static at => Get("/a" + at.ToString(CultureInfo.InvariantCulture)))];
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(limit), cancellationToken), "the snapshot was written");
        (int accepted, string table) = await AskAsync(place.Folder, cancellationToken);
        Check.Equal(0, accepted, table);
        Check.Contains("1001 of 1001 addresses", table);

        byte[] tooMany = JsonSerializer.SerializeToUtf8Bytes(place.List([.. limit, Get("/extra")]), AddressListJson.Default.AddressList);
        await File.WriteAllBytesAsync(place.Path, tooMany, cancellationToken);
        (int rejected, string count) = await AskAsync(place.Folder, cancellationToken);
        Check.Equal(3, rejected, count);
        Check.Contains("more than 1,001 addresses", count);

        await using (FileStream file = new(place.Path, FileMode.Open, FileAccess.Write))
        {
            file.SetLength(16 * 1024 * 1024 + 1);
        }

        (int huge, string size) = await AskAsync(place.Folder, cancellationToken);
        Check.Equal(3, huge, size);
        Check.Contains("too large", size);
        Check.True(!await AddressFiles.WriteAsync(place.Folder, place.List(Get("/" + new string('a', 16 * 1024 * 1024))), cancellationToken),
            "the writer also refuses a file over 16 MB");
    }

    [Test]
    private static async Task The_reader_refuses_links_and_open_permissions(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using Place place = new();
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello")), cancellationToken), "the snapshot was written");
        string live = Path.GetDirectoryName(place.Path) ?? "";
        string older = Path.Combine(place.Folder, "older.json");
        File.Move(place.Path, older);
        File.CreateSymbolicLink(place.Path, older);
        (int linked, string refused) = await AskAsync(place.Folder, cancellationToken);
        Check.Equal(3, linked, refused);
        Check.Contains("is a link", refused);
        File.Delete(place.Path);
        Check.True(await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello")), cancellationToken), "the snapshot was written");
        foreach ((string path, string[] flags) in new (string, string[])[]
        {
            (older, ["--since", older]), (place.Path, []), (live, []), (place.Folder, []),
        })
        {
            UnixFileMode privateMode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, privateMode | UnixFileMode.OtherRead);
            (int code, string text) = await AskAsync(place.Folder, cancellationToken, flags);
            File.SetUnixFileMode(path, privateMode);
            Check.Equal(3, code, text);
            Check.Contains("cannot be opened safely", text);
            Check.DoesNotContain("/hello", text);
        }
    }

    [Test]
    private static async Task The_writer_refuses_an_open_folder(CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        using Place place = new();
        string live = Path.GetDirectoryName(place.Path) ?? "";
        Directory.CreateDirectory(live);
        File.SetUnixFileMode(live, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.OtherRead);
        Check.True(!await AddressFiles.WriteAsync(place.Folder, place.List(Get("/hello")), cancellationToken), "an open folder must be refused");
        Check.True(!File.Exists(place.Path), "no address list may be left in an open folder");
    }

    private static ListedAddress Get(string path, string access = ListedAddress.Everybody) => new("GET", path, access, [], [], 0);

    private static async Task<(int Code, string Text)> AskAsync(string folder, CancellationToken cancellationToken, params string[] flags)
    {
        using StringWriter output = new(CultureInfo.InvariantCulture);
        int code = await AgniWatch.Tool.Program.RunAsync(["addresses", "--log", folder, .. flags], output, output, TimeProvider.System, cancellationToken);
        return (code, output.ToString());
    }

    private sealed class Place : IDisposable
    {
        public string Folder { get; } = PrivateTestFolder.Create("agni-addresses-");

        public string Path => System.IO.Path.Combine(Folder, "live", "addresses.json");

        public AddressList List(params ListedAddress[] addresses) => new(5180, Folder, addresses);

        public void Dispose() => Directory.Delete(Folder, recursive: true);
    }
}
