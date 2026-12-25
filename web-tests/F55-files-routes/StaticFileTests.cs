using System.Net.Http.Headers;
using System.Text;
using Agni.TestRunner;
using Agni.Web.Tests.Routes;

namespace Agni.Web.Tests.FilesRoutes;

internal static class StaticFileTests
{
    private const int NotServed = 0;

    private static readonly string[] s_contents = ["<p>thanks</p>", "body {", "0123456789", "hidden", "staff only", "static \""];

    private static readonly Dictionary<string, string> s_signedIn = new() { ["Cookie"] = "__Host-session=" + FileRouteKit.Session };

    [Test]
    private static async Task Static_files_come_only_from_the_build_list(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("statics", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        await kit.StartAsync(cancellationToken).ConfigureAwait(false);
        string longName = "/app/" + new string('a', 300) + ".html";
        (string What, string Method, string Path, Dictionary<string, string>? Headers, int Status, string Shows)[] rows =
        [
            ("a page", "GET", "/app/thanks.html", null, 200, "Content-Type: text/html"),
            ("safety headers", "GET", "/app/thanks.html", null, 200, "X-Content-Type-Options: nosniff"),
            ("a script rule", "GET", "/app/thanks.html", null, 200, "Content-Security-Policy: script-src 'self'"),
            ("a tag", "GET", "/app/css/app.css", null, 200, "ETag: \""),
            ("a nested file", "GET", "/app/css/app.css", null, 200, "body { color: black; }"),
            ("ranges are offered", "GET", "/app/notes.txt", null, 200, "Accept-Ranges: bytes"),
            ("a part", "GET", "/app/notes.txt", new() { ["Range"] = "bytes=2-4" }, 206, "Content-Range: bytes 2-4/10"),
            ("the part itself", "GET", "/app/notes.txt", new() { ["Range"] = "bytes=2-4" }, 206, "\n234"),
            ("the last bytes", "GET", "/app/notes.txt", new() { ["Range"] = "bytes=-3" }, 206, "\n789"),
            ("a part past the end", "GET", "/app/notes.txt", new() { ["Range"] = "bytes=20-" }, 416, "Content-Range: " + new ContentRangeHeaderValue(10)),
            ("only the head", "HEAD", "/app/notes.txt", null, 200, "Content-Length: 10"),
            ("a hidden file", "GET", "/app/.secret", null, NotServed, string.Empty),
            ("dot dot", "GET", "/app/../shop.agni", null, NotServed, string.Empty),
            ("dot dot written as %2e", "GET", "/app/%2e%2e/shop.agni", null, NotServed, string.Empty),
            ("a dot as %2e", "GET", "/app/%2ethanks.html", null, NotServed, string.Empty),
            ("a slash as %2f", "GET", "/app/css%2fapp.css", null, NotServed, string.Empty),
            ("a back slash", "GET", "/app/css%5capp.css", null, NotServed, string.Empty),
            ("two slashes", "GET", "/app" + FileRouteKit.Slashes + "thanks.html", null, NotServed, string.Empty),
            ("a drive letter", "GET", "/app/C:/Windows/win.ini", null, NotServed, string.Empty),
            ("a colon stream", "GET", "/app/thanks.html::$DATA", null, NotServed, string.Empty),
            ("a null", "GET", "/app/thanks.html%00.png", null, NotServed, string.Empty),
            ("a long name", "GET", longName, null, NotServed, string.Empty),
            ("a look-alike letter", "GET", "/app/th%D0%B0nks.html", null, NotServed, string.Empty),
            ("another case", "GET", "/app/THANKS.HTML", null, NotServed, string.Empty),
            ("the folder itself", "GET", "/app", null, NotServed, string.Empty),
            ("a file outside the folder", "GET", "/app/shop.agni", null, NotServed, string.Empty),
            ("no changes", "POST", "/app/thanks.html", null, NotServed, string.Empty),
            ("signed-in files without a person", "GET", "/staff/list.txt", null, 401, "no-login"),
            ("signed-in files for a person", "GET", "/staff/list.txt", s_signedIn, 200, "staff only"),
            ("signed-in files are private", "GET", "/staff/list.txt", s_signedIn, 200, "private"),
        ];
        foreach (var row in rows)
        {
            (int status, string shown) = await kit.AskAsync(row.Method, row.Path, cancellationToken, headers: row.Headers).ConfigureAwait(false);
            if (row.Status == NotServed)
            {
                Check.True(status is 400 or 404 && !s_contents.Any(shown.Contains), row.What + " was served\n" + shown);
                continue;
            }

            Check.Equal(row.Status, status, row.What + "\n" + shown);
            Check.Contains(row.Shows, shown);
        }

        (int _, string first) = await kit.AskAsync("GET", "/app/notes.txt", cancellationToken).ConfigureAwait(false);
        string tag = first.Split("ETag: ")[1].Split('\n')[0].Trim();
        (int same, string unchanged) = await kit.AskAsync("GET", "/app/notes.txt", cancellationToken, headers: new Dictionary<string, string> { ["If-None-Match"] = tag }).ConfigureAwait(false);
        Check.Equal(304, same, unchanged);
        Check.True(!unchanged.Contains("0123456789", StringComparison.Ordinal), "a 304 has no body");

        string copies = Path.Combine(kit.Folder, "bin", "statics.files");
        await File.WriteAllTextAsync(Path.Combine(kit.Folder, "site", "notes.txt"), "9876543210", cancellationToken).ConfigureAwait(false);
        (int built, string shownBuilt) = await kit.AskAsync("GET", "/app/notes.txt", cancellationToken).ConfigureAwait(false);
        Check.Equal(200, built, shownBuilt);
        Check.Contains("0123456789", shownBuilt);

        string notes = CopyOf(copies, "0123456789");
        DateTime written = File.GetLastWriteTimeUtc(notes);
        await File.WriteAllTextAsync(notes, "9876543210", cancellationToken).ConfigureAwait(false);
        File.SetLastWriteTimeUtc(notes, written);
        (int changed, string shownChanged) = await kit.AskAsync("GET", "/app/notes.txt", cancellationToken).ConfigureAwait(false);
        Check.Equal(404, changed, "a file changed after the build, with its length and time kept\n" + shownChanged);
        string thanks = CopyOf(copies, "<p>thanks</p>");
        File.Delete(thanks);
        File.CreateSymbolicLink(thanks, Path.Combine(kit.Folder, "private", "list.txt"));
        (int linked, string shownLinked) = await kit.AskAsync("GET", "/app/thanks.html", cancellationToken).ConfigureAwait(false);
        Check.Equal(404, linked, "a file exchanged for a link after the build\n" + shownLinked);
        string log = await kit.StopAsync().ConfigureAwait(false);
        Check.Contains("the static file /app/notes.txt is not served because it changed after the build", log);
        Check.Contains("the static file /app/thanks.html is not served because it is missing, or it or its folder became a link", log);
        await MovedProgramAsync(cancellationToken).ConfigureAwait(false);
    }

    private static string CopyOf(string folder, string content) =>
        Directory.EnumerateFiles(folder).Single(path => string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal));

    private static async Task MovedProgramAsync(CancellationToken cancellationToken)
    {
        byte[] large = new byte[200_000];
        new Random(5).NextBytes(large);
        string moved = FileRouteKit.NewFolder("elsewhere");
        try
        {
            string first;
            await using (FileRouteKit kit = await FileRouteKit.CompileAsync("moved", FileRouteKit.Sample("moved"), cancellationToken, folder =>
            {
                FileRouteKit.Site(folder);
                File.WriteAllBytes(Path.Combine(folder, "site", "large.bin"), large);
            }).ConfigureAwait(false))
            {
                first = kit.Folder;
                foreach (string file in Directory.EnumerateFiles(Path.Combine(first, "bin"), "*", SearchOption.AllDirectories))
                {
                    string copy = Path.Combine(moved, Path.GetRelativePath(Path.Combine(first, "bin"), file));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(file, copy);
                    byte[] content = await File.ReadAllBytesAsync(copy, cancellationToken).ConfigureAwait(false);
                    string site = Path.Combine(first, "site");
                    Check.True(content.AsSpan().IndexOf(Encoding.UTF8.GetBytes(site)) < 0 && content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(site)) < 0
                        && content.AsSpan().IndexOf(Encoding.Unicode.GetBytes(Uri.EscapeDataString(site))) < 0, "a built file tells the folder of the building machine: " + copy);
                }

                Directory.Move(Path.Combine(first, "site"), Path.Combine(first, "gone"));
                Directory.Move(Path.Combine(first, "bin", "moved.files"), Path.Combine(first, "bin", "gone"));
            }

            await using ServedSite served = await ServedSite.StartAsync([Path.Combine(moved, "moved.dll")], moved, cancellationToken).ConfigureAwait(false);
            Check.Equal("<p>thanks</p>", await served.Client.GetStringAsync(new Uri("/app/thanks.html", UriKind.Relative), cancellationToken).ConfigureAwait(false), "a program copied to another folder brings its files");
            byte[] whole = await served.Client.GetByteArrayAsync(new Uri("/app/large.bin", UriKind.Relative), cancellationToken).ConfigureAwait(false);
            Check.True(whole.AsSpan().SequenceEqual(large), "a file of several parts arrives whole");
            using var asked = new HttpRequestMessage(HttpMethod.Get, "/app/large.bin");
            asked.Headers.Range = new RangeHeaderValue(65_530, 131_080);
            using HttpResponseMessage part = await served.Client.SendAsync(asked, cancellationToken).ConfigureAwait(false);
            Check.True((await part.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(large.AsSpan(65_530, 65_551)), "a part that crosses the checked parts");

            string stored = Directory.EnumerateFiles(Path.Combine(moved, "moved.files")).Single(static path => new FileInfo(path).Length == 200_000);
            DateTime written = File.GetLastWriteTimeUtc(stored);
            byte[] spoiled = [.. large];
            spoiled[150_000] ^= 1;
            await File.WriteAllBytesAsync(stored, spoiled, cancellationToken).ConfigureAwait(false);
            File.SetLastWriteTimeUtc(stored, written);
            bool cut = false;
            try
            {
                await served.Client.GetByteArrayAsync(new Uri("/app/large.bin", UriKind.Relative), cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException)
            {
                cut = true;
            }

            Check.True(cut, "a byte changed far inside a large file is never sent");
        }
        finally
        {
            Directory.Delete(moved, recursive: true);
        }
    }
}
