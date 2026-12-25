using System.Text;
using Agni.TestRunner;
using Agni.Web.Tests.FilesCalls;

namespace Agni.Web.Tests.FilesRoutes;

internal static class UploadTests
{
    private const string Png = "image/png";

    [Test]
    private static async Task Links_and_redirects_answer_with_addresses_of_this_site(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("links", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        await kit.StartAsync(cancellationToken).ConfigureAwait(false);
        (string What, string Method, string Path, int Status, string Shows)[] rows =
        [
            ("a link to a route", "GET", "/where/5", 200, "\n/items/5"),
            ("values are encoded", "GET", "/where-find/a%20b%3F%23%26c", 200, "\n/find/a%20b%3F%23%26c /find/a%20b%3F%23%26c?sort=Cheapest&page=2"),
            ("a slash in a value", "GET", "/where-find/x%2Fy", 400, "bad-address"),
            ("a redirect to a file", "POST", "/thanks", 303, "Location: /app/thanks.html"),
            ("a redirect to a route", "POST", "/go/7", 303, "Location: /items/7"),
            ("a redirect to another site", "GET", "/help", 303, "Location: " + FileRouteKit.Calls + "/shop"),
            ("the linked route", "GET", "/items/7", 200, "\nitem 7"),
        ];
        foreach (var row in rows)
        {
            (int status, string shown) = await kit.AskAsync(row.Method, row.Path, cancellationToken).ConfigureAwait(false);
            Check.Equal(row.Status, status, row.What + "\n" + shown);
            Check.Contains(row.Shows, shown);
        }
    }

    [Test]
    private static async Task Uploads_are_kept_checked_sent_and_removed(CancellationToken cancellationToken)
    {
        await using FileRouteKit kit = await FileRouteKit.CompileAsync("uploads", FileRouteKit.Sample("shop"), cancellationToken).ConfigureAwait(false);
        await kit.StartAsync(cancellationToken).ConfigureAwait(false);
        byte[] picture = ImageSamples.Png(ImageSamples.Chunk("tEXt", Encoding.ASCII.GetBytes("comment\0<script>alert(1)</script>")));
        var named = new Dictionary<string, string> { ["Content-Disposition"] = "attachment; filename=\"../../cat\u0007.png\"" };
        (int status, string shown) = await kit.AskAsync("POST", "/items/3/photo", cancellationToken, picture, Png, named).ConfigureAwait(false);
        Check.Equal(200, status, shown);
        string answer = shown.Split('\n')[^1].Trim('"');
        string kept = answer.Split(' ')[0];
        Check.Equal("cat.png", answer.Split(' ')[1], "the visitor's name is only shown, without folders or control letters");
        Check.True(FileRoutes.IsKeptName(kept), "the kept name is made by the framework: " + kept);
        byte[] stored = await File.ReadAllBytesAsync(Path.Combine(kit.Files, kept), cancellationToken).ConfigureAwait(false);
        Check.True(!Encoding.ASCII.GetString(stored).Contains("<script>", StringComparison.Ordinal), "a picture with a script is kept without it");

        (int sent, string download) = await kit.AskAsync("GET", "/photos/" + kept, cancellationToken).ConfigureAwait(false);
        Check.Equal(200, sent, download);
        Check.Contains("Content-Disposition: attachment; filename*=UTF-8''item-5.png", download);
        Check.Contains("Content-Type: application/octet-stream", download);
        Check.Contains("X-Content-Type-Options: nosniff", download);

        (string What, string Path, byte[] Body, string Type, int Status, string Shows)[] rows =
        [
            ("a script named as a picture", "/items/3/photo", Encoding.ASCII.GetBytes("<script>alert(1)</script>"), Png, 422, "The picture was not kept"),
            ("a JPEG where only PNG is kept", "/items/3/drawing", ImageSamples.JpegOfSize(4, 4), "image/jpeg", 422, "The picture was not kept"),
            ("a PNG where only PNG is kept", "/items/3/drawing", ImageSamples.Png(), Png, 200, ".png"),
            ("a body that is too large", "/items/3/photo", new byte[2_100_000], Png, 413, "too-large"),
            ("a body that is not a picture", "/items/3/photo", Encoding.ASCII.GetBytes("{}"), "application/json", 415, "wrong-type"),
        ];
        foreach (var row in rows)
        {
            (int got, string said) = await kit.AskAsync("POST", row.Path, cancellationToken, row.Body, row.Type).ConfigureAwait(false);
            Check.Equal(row.Status, got, row.What + "\n" + said);
            Check.Contains(row.Shows, said);
        }

        Task<(int Status, string Shown)>[] many = [.. Enumerable.Range(0, 50).Select(_ => kit.AskAsync("POST", "/items/4/photo", cancellationToken, ImageSamples.Png(), Png))];
        (int Status, string Shown)[] done = await Task.WhenAll(many).ConfigureAwait(false);
        Check.True(done.All(static d => d.Status == 200), "50 uploads at once: " + string.Join(", ", done.Select(static d => d.Status)));
        Check.Equal(50, done.Select(static d => d.Shown.Split('\n')[^1]).Distinct(StringComparer.Ordinal).Count(), "every upload is kept under its own name");

        await LeaveDuringUploadAsync(kit, cancellationToken).ConfigureAwait(false);
        await LeaveDuringDownloadAsync(kit, cancellationToken).ConfigureAwait(false);
        (int removed, string removedShown) = await kit.AskAsync("DELETE", "/photos/" + kept, cancellationToken).ConfigureAwait(false);
        Check.Equal(204, removed, removedShown);
        Check.True(!File.Exists(Path.Combine(kit.Files, kept)), "files.remove deletes the kept file");
        (int missing, string missingShown) = await kit.AskAsync("GET", "/photos/" + kept, cancellationToken).ConfigureAwait(false);
        Check.Equal(500, missing, "a missing file is an unexpected failure\n" + missingShown);
        (int other, string otherShown) = await kit.AskAsync("GET", "/photos/shop.agni", cancellationToken).ConfigureAwait(false);
        Check.Equal(500, other, "only kept files are sent\n" + otherShown);
        for (int i = 0; i < 100 && Directory.EnumerateFiles(kit.Uploads).Any(); i++)
        {
            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        Check.Equal(0, Directory.EnumerateFiles(kit.Uploads).Count(), "unfinished uploads disappear");
        Check.Equal(0, Directory.EnumerateFiles(Path.Combine(kit.Files, "unfinished")).Count(), "the store keeps no half files");
        string log = await kit.StopAsync().ConfigureAwait(false);
        Check.Contains("The file to send is not in the files folder.", log);
    }

    private static async Task LeaveDuringDownloadAsync(FileRouteKit kit, CancellationToken cancellationToken)
    {
        string name = new string('A', 32) + ".png";
        await File.WriteAllBytesAsync(Path.Combine(kit.Files, name), new byte[8_000_000], cancellationToken).ConfigureAwait(false);
        using (HttpResponseMessage answer = await kit.Client.GetAsync(new Uri("/photos/" + name, UriKind.Relative), HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
        {
            Check.Equal(200, (int)answer.StatusCode, "a large download starts");
            Stream stream = await answer.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using (stream.ConfigureAwait(false))
            {
                byte[] piece = new byte[16_384];
                Check.True(await stream.ReadAsync(piece, cancellationToken).ConfigureAwait(false) > 0, "the first piece arrives");
            }
        }

        (int after, string shown) = await kit.AskAsync("GET", "/items/7", cancellationToken).ConfigureAwait(false);
        Check.Equal(200, after, "the site still answers after a visitor left a download\n" + shown);
        (int removed, string removedShown) = await kit.AskAsync("DELETE", "/photos/" + name, cancellationToken).ConfigureAwait(false);
        Check.Equal(204, removed, removedShown);
    }

    private static async Task LeaveDuringUploadAsync(FileRouteKit kit, CancellationToken cancellationToken)
    {
        using var leaving = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var body = new EndlessBody(leaving);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/items/5/photo") { Content = new StreamContent(body) };
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(Png);
        try
        {
            using HttpResponseMessage answer = await kit.Client.SendAsync(request, leaving.Token).ConfigureAwait(false);
            Check.True(false, "the upload was answered although the visitor left: " + (int)answer.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        catch (HttpRequestException)
        {
        }
    }

    private sealed class EndlessBody(CancellationTokenSource leave) : Stream
    {
        private long _sent;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_sent > 200_000)
            {
                await leave.CancelAsync().ConfigureAwait(false);
                await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            }

            int count = Math.Min(buffer.Length, 4096);
            buffer.Span[..count].Clear();
            _sent += count;
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
