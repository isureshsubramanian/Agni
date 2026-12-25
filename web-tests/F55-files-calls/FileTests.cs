using System.Net.Http.Headers;
using System.Text;
using Agni.TestRunner;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Agni.Web.Tests.FilesCalls;

internal static class FileTests
{
    [Test]
    private static async Task Unsafe_names_and_links_are_refused(CancellationToken token)
    {
        using var folder = new TestFolder();
        string root = Directory.CreateDirectory(folder.File("store")).FullName;
        var files = new Files(root);
        foreach (string? name in new[] { null, "", ".", "..", "a/b", "a\\b", "C:x", "a:b", "a\0b", "a\nb",
            "a\u0080b", "bad.", "bad ", "a\ud800", "COM¹.png", "con .jpg", "Lpt9", "AUX.txt", "NUL", "PRN", "CONIN$" })
        {
            token.ThrowIfCancellationRequested();
            using FileStream? stream = files.Open(name!);
            Check.True(stream is null, "Unsafe name accepted.");
        }

        string outside = folder.File("outside.txt");
        File.WriteAllText(outside, "outside");
        File.CreateSymbolicLink(System.IO.Path.Combine(root, "linked.txt"), outside);
        Directory.CreateDirectory(System.IO.Path.Combine(root, "directory.txt"));
        foreach (string name in new[] { "linked.txt", "directory.txt", "absent.txt", new string('a', 300) })
        {
            using FileStream? stream = files.Open(name);
            Check.True(stream is null, name);
        }

        string removable = System.IO.Path.Combine(root, "removable.txt");
        File.WriteAllText(removable, "inside");
        files.Remove("removable.txt");
        foreach (string? name in new[] { "removable.txt", "linked.txt", "directory.txt", "../outside.txt", "unfinished", new string('a', 300), "", null })
        {
            files.Remove(name!);
        }

        Check.True(!File.Exists(removable) && File.Exists(outside), "Remove deleted the wrong file.");
        Check.True(Directory.Exists(System.IO.Path.Combine(root, "directory.txt")), "Remove deleted a folder.");
        string swapped = System.IO.Path.Combine(root, "swapped.txt");
        for (int round = 0; round < 300; round++)
        {
            token.ThrowIfCancellationRequested();
            File.WriteAllText(swapped, "inside");
            string link = folder.File("link" + round);
            File.CreateSymbolicLink(link, outside);
            Task swap = Task.Run(() => SwapIn(link, swapped), token);
            for (bool last = false; !last;)
            {
                last = swap.IsCompleted;
                using FileStream? stream = files.Open("swapped.txt");
                if (stream is not null)
                {
                    using var reader = new StreamReader(stream);
                    Check.Equal("inside", reader.ReadToEnd());
                }
            }

            await swap.ConfigureAwait(false);
            using (FileStream? stream = files.Open("swapped.txt"))
            {
                Check.True(stream is null, "The swapped link was followed.");
            }

            File.Delete(swapped);
        }

        Directory.Move(root, folder.File("original"));
        Directory.CreateSymbolicLink(root, folder.Path);
        using (FileStream? stream = files.Open("outside.txt"))
        {
            Check.True(stream is null, "The replacement root was followed.");
        }

        using (var upload = new MemoryStream(ImageSamples.Png()))
        {
            await ExpectAsync<IOException>(() => files.KeepAsync(upload, "a.png", token)).ConfigureAwait(false);
        }

        await ExpectAsync<IOException>(() => Task.FromResult(new Files(root))).ConfigureAwait(false);
    }

    [Test]
    private static async Task Png_metadata_and_trailers_are_removed(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path);
        const string visitorName = "../visitor.html";
        byte[] plain = ImageSamples.Png();
        byte[] incoming = [.. ImageSamples.Png(ImageSamples.Chunk("tEXt", "Berlin"u8.ToArray()),
            ImageSamples.Chunk("eXIf", "Berlin"u8.ToArray())), .. "<script>Berlin"u8];
        using var stream = new MemoryStream(incoming);
        StoredUpload saved = await files.KeepAsync(stream, visitorName, token).ConfigureAwait(false);
        Check.Equal(visitorName, saved.DisplayName);
        Check.Equal("image/png", saved.ContentType);
        Check.True(saved.Name.Length == 36 && saved.Name.EndsWith(".png", StringComparison.Ordinal), saved.Name);
        byte[] cleaned = await File.ReadAllBytesAsync(folder.File(saved.Name), token).ConfigureAwait(false);
        Check.True(plain.AsSpan().SequenceEqual(cleaned), "PNG changed outside the stripped chunks.");

        byte[] animation = ImageSamples.Chunk("acTL", new byte[8]);
        byte[] frame = ImageSamples.Chunk("fcTL", new byte[26]);
        byte[] frameData = ImageSamples.Chunk("fdAT", "0000Berlin"u8.ToArray());
        byte[] palette = ImageSamples.Chunk("PLTE", new byte[6]);
        byte[] indexed = ImageSamples.Png(palette, ImageSamples.Chunk("tRNS", new byte[2]));
        indexed[25] = 3;
        byte[] moving = [.. ImageSamples.Png(animation, frame)[..^12], .. frame, .. frameData, .. plain[^12..]];
        foreach ((byte[] given, byte[] kept) in new (byte[], byte[])[]
        {
            ([.. ImageSamples.Png(frame)[..^12], .. frame, .. frameData, .. plain[^12..]], plain),
            (moving, moving), (indexed, indexed),
            (ImageSamples.Png(ImageSamples.Chunk("tRNS", new byte[6])), ImageSamples.Png(ImageSamples.Chunk("tRNS", new byte[6]))),
        })
        {
            using var input = new MemoryStream(given);
            StoredUpload result = await files.KeepAsync(input, visitorName, token).ConfigureAwait(false);
            byte[] output = await File.ReadAllBytesAsync(folder.File(result.Name), token).ConfigureAwait(false);
            Check.True(kept.AsSpan().SequenceEqual(output), "PNG animation or transparency changed.");
        }

        byte[] large = ImageSamples.Png(9_900_000);
        Task<StoredUpload>[] uploads = Enumerable.Range(0, 20).Select(async _ =>
        {
            using var uploadStream = new MemoryStream(large);
            return await files.KeepAsync(uploadStream, visitorName, token).ConfigureAwait(false);
        }).ToArray();
        StoredUpload[] savedTogether = await Task.WhenAll(uploads).ConfigureAwait(false);
        Check.Equal(20, savedTogether.Select(static upload => upload.Name).Distinct(StringComparer.Ordinal).Count());
        foreach (StoredUpload upload in savedTogether)
        {
            Check.Equal((long)large.Length, new FileInfo(folder.File(upload.Name)).Length);
        }
    }

    [Test]
    private static async Task Jpeg_orientation_is_kept_without_metadata_or_thumbnail(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path);
        byte[] orientation = [.. "Exif\0\0MM\0*"u8, 0, 0, 0, 8, 0, 1, 1, 0x12, 0, 3, 0, 0, 0, 1, 0, 6, 0, 0, 0, 0, 0, 0];
        byte[] jfif = [.. "JFIF\0"u8, 1, 1, 0, 0, 1, 0, 1, 0, 0];
        byte[][] extra =
        [
            ImageSamples.Segment(0xe0, [.. jfif[..12], 2, 2, .. "BerlinBerlin"u8]),
            ImageSamples.Segment(0xe0, [.. "JFXX\0Berlin"u8]),
            ImageSamples.Segment(0xe1, [.. orientation, .. "Berlin"u8]),
            ImageSamples.Segment(0xee, "Berlin"u8.ToArray()),
            ImageSamples.Segment(0xf0, "Berlin"u8.ToArray()),
            ImageSamples.Segment(0xfe, "Berlin"u8.ToArray()),
        ];
        byte[] scan = [.. Enumerable.Repeat((byte)3, 16382), 0xff, 0, 0xff, 0xff, 0xd0, 7];
        using var stream = new MemoryStream([.. ImageSamples.Jpeg(extra, scan), .. "Berlin"u8]);
        StoredUpload saved = await files.KeepAsync(stream, "visitor.png", token).ConfigureAwait(false);
        byte[] cleaned = await File.ReadAllBytesAsync(folder.File(saved.Name), token).ConfigureAwait(false);
        Check.Equal("image/jpeg", saved.ContentType);
        byte[] expectedScan = [.. scan[..16384], 0xff, 0xd0, 7];
        byte[] expected = ImageSamples.Jpeg([ImageSamples.Segment(0xe0, jfif), ImageSamples.Segment(0xe1, orientation)], expectedScan);
        Check.True(expected.AsSpan().SequenceEqual(cleaned), "JPEG structure or scan changed.");

        byte[] tables = ImageSamples.Jpeg([
            ImageSamples.Segment(0xdb, [0, .. new byte[64], 0x11, .. new byte[128]]),
            ImageSamples.Segment(0xc4, [0, 1, .. new byte[15], 7, 0x13, 0, 2, .. new byte[14], 1, 2]),
            ImageSamples.Segment(0xcc, [0x11, 5]), ImageSamples.Segment(0xdd, [0, 4])]);
        foreach (byte[] picture in new[] { tables, ImageSamples.JpegWithScans(100) })
        {
            using var input = new MemoryStream(picture);
            StoredUpload result = await files.KeepAsync(input, "a.jpg", token).ConfigureAwait(false);
            byte[] output = await File.ReadAllBytesAsync(folder.File(result.Name), token).ConfigureAwait(false);
            Check.True(picture.AsSpan().SequenceEqual(output), "Valid JPEG tables or scans changed.");
        }
    }

    [Test]
    private static async Task Icc_profiles_keep_the_exact_limit(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path);
        foreach (int size in new[] { 65536, 65537 })
        {
            byte[] png = ImageSamples.Png(ImageSamples.Chunk("iCCP", [.. "Berlin\0\0"u8, .. new byte[size]]));
            byte[] renamed = ImageSamples.Png(ImageSamples.CheckedChunk("iCCP", [.. "icc\0\0"u8, .. new byte[size]]));
            byte[] first = ImageSamples.JpegProfile(1, 2, 40000);
            byte[] second = ImageSamples.JpegProfile(2, 2, size - 40000);
            byte[] jpeg = ImageSamples.Jpeg([second, first]);
            byte[] baseline = ImageSamples.Jpeg([]);
            byte[] withProfile = [.. baseline[..15], .. first, .. second, .. baseline[15..]];
            foreach (var picture in new (byte[] Bytes, byte[] Expected)[]
            {
                (png, size == 65536 ? renamed : ImageSamples.Png()),
                (jpeg, size == 65536 ? withProfile : baseline),
                (ImageSamples.Jpeg([first]), ImageSamples.Jpeg([])),
            })
            {
                using var stream = new MemoryStream(picture.Bytes);
                StoredUpload saved = await files.KeepAsync(stream, "picture", token).ConfigureAwait(false);
                byte[] kept = await File.ReadAllBytesAsync(folder.File(saved.Name), token).ConfigureAwait(false);
                Check.True(picture.Expected.AsSpan().SequenceEqual(kept), $"ICC profile rewrite for {saved.ContentType} at {size} bytes.");
            }
        }
    }

    [Test]
    private static async Task Bad_uploads_leave_no_entries(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path, maxUploadBytes: 2048);
        byte[] good = ImageSamples.Png();
        byte[] photo = ImageSamples.Jpeg([]);
        List<byte[]> inputs =
        [
            [], "<script>alert(1)</script>"u8.ToArray(), "<svg onload=x>"u8.ToArray(),
            "GIF89a......"u8.ToArray(), good[..60], [0xff, 0xd8, 0xff], new byte[2049],
            [.. good[..8], .. ImageSamples.Chunk("IHDR", []), .. good[33..]],
            [.. good[..8], 0x7f, 255, 255, 255, .. "IHDR"u8],
            [.. good[..33], 0, 0, 8, 0, .. "IDAT"u8, .. good[41..]],
            [.. good[..8], .. good[33..]],
            [.. good[..33], .. good[8..]],
            [.. good[..33], .. good[^12..]],
            [.. good[..33], .. ImageSamples.Chunk("ABCD", []), .. good[33..]],
            [.. good[..33], .. ImageSamples.Chunk("a1CD", []), .. good[33..]],
            ImageSamples.PngOfSize(10001, 5000), ImageSamples.PngOfSize(0, 10), ImageSamples.PngOfSize(uint.MaxValue, uint.MaxValue),
            ImageSamples.JpegOfSize(65535, 65535), ImageSamples.JpegOfSize(10, 0),
            photo[..^2], photo[..^10], photo[..20], [0xff, 0xd8, 0xff, 0xd9],
            [.. photo[..2], .. photo[15..]],
            [.. photo[..15], 0xff, 0xd9],
            [.. photo[..2], 1, .. photo[2..]],
            [.. photo[..2], 0xff, 0xe0, 0, 1, .. photo[2..]],
            .. HiddenInJpeg(photo), .. HiddenInPng(), ImageSamples.JpegWithScans(101),
        ];
        foreach (string chunk in new[] { "gAMA", "sBIT", "pHYs", "tRNS", "PLTE" })
        {
            inputs.Add([.. good[..33], .. ImageSamples.Chunk(chunk, Enumerable.Repeat((byte)90, 1200).ToArray()), .. good[33..]]);
        }

        foreach (byte[] bytes in inputs)
        {
            using var stream = new MemoryStream(bytes);
            await RefusedAsync(() => files.KeepAsync(stream, "bad.png", token),
                bytes.Length > 2048 ? UploadFailure.TooLarge : UploadFailure.BadPicture).ConfigureAwait(false);
            Check.Equal(0, CountFiles(folder), "An incomplete upload was left behind.");
        }
    }

    [Test]
    private static async Task Upload_limits_stop_the_reading(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path, maxUploadBytes: 2048);
        foreach (var row in new (int Size, long Limit, long? Announced, bool Kept, long Read)[]
        {
            (2048, 2048, 2048, true, 2048),
            (2048, 2047, null, false, 2048),
            (100_000, 2048, null, false, 2049),
            (100_000, 2048, 100_000, false, 0),
            (100_000, 100_000, 100_000, true, 100_000),
            (100_000, 20_000, 10, false, 20_001),
        })
        {
            byte[] picture = ImageSamples.Png(row.Size - ImageSamples.Png(0).Length);
            using var stream = new MemoryStream(picture);
            Task<StoredUpload> Keep() => files.KeepAsync(stream, "a.png", row.Limit, row.Announced, token);
            int before = CountFiles(folder);
            if (row.Kept)
            {
                await Keep().ConfigureAwait(false);
            }
            else
            {
                await RefusedAsync(Keep, UploadFailure.TooLarge).ConfigureAwait(false);
            }

            Check.Equal(row.Read, stream.Position);
            Check.Equal(before + (row.Kept ? 1 : 0), CountFiles(folder));
        }

        using var exact = new MemoryStream(ImageSamples.PngOfSize(10000, 5000));
        await files.KeepAsync(exact, "a.png", token).ConfigureAwait(false);
    }

    [Test]
    private static async Task Scanner_and_interrupted_uploads_leave_no_entries(CancellationToken token)
    {
        using var folder = new TestFolder();
        int scans = 0;
        var files = new Files(folder.Path, scanner: async (stream, stop) =>
        {
            scans++;
            Check.True(stop == token && !stream.CanWrite, "Scanner did not get read-only data and its stop token.");
            byte[] signature = new byte[2];
            await stream.ReadExactlyAsync(signature, stop).ConfigureAwait(false);
            Check.True(signature is [0x89, 0x50], "Scanner saw the wrong stream.");
            return false;
        });
        using (var valid = new MemoryStream(ImageSamples.Png()))
        {
            await RefusedAsync(() => files.KeepAsync(valid, "scan.png", token), UploadFailure.RefusedByScanner).ConfigureAwait(false);
        }

        using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var interrupted = new InterruptedUpload(ImageSamples.Png());
        Task upload = files.KeepAsync(interrupted, "partial.png", stopped.Token);
        await interrupted.Waiting.Task.WaitAsync(token).ConfigureAwait(false);
        await stopped.CancelAsync().ConfigureAwait(false);
        await ExpectAsync<OperationCanceledException>(() => upload).ConfigureAwait(false);
        Check.Equal(1, scans);
        Check.Equal(0, CountFiles(folder), "An unpublished file became visible.");

        var never = new TaskCompletionSource<bool>();
        var scannerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stubborn = new Files(folder.Path, scanner: (_, _) =>
        {
            scannerStarted.SetResult();
            return new ValueTask<bool>(never.Task);
        });
        using var given = new MemoryStream(ImageSamples.Png());
        using var impatient = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task scanning = stubborn.KeepAsync(given, "a.png", impatient.Token);
        await scannerStarted.Task.WaitAsync(token).ConfigureAwait(false);
        await impatient.CancelAsync().ConfigureAwait(false);
        await ExpectAsync<OperationCanceledException>(() => scanning.WaitAsync(TimeSpan.FromSeconds(3), token)).ConfigureAwait(false);
        Check.Equal(0, CountFiles(folder));

        string unfinished = Directory.GetDirectories(folder.Path).Single();
        await File.WriteAllTextAsync(System.IO.Path.Combine(unfinished, "abandoned"), "half", token).ConfigureAwait(false);
        using var live = new InterruptedUpload(ImageSamples.Png());
        using var end = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task running = files.KeepAsync(live, "live.png", end.Token);
        await live.Waiting.Task.WaitAsync(token).ConfigureAwait(false);
        _ = new Files(folder.Path);
        Check.Equal(1, CountFiles(folder), "Only the running upload may stay after a restart.");
        await end.CancelAsync().ConfigureAwait(false);
        await ExpectAsync<OperationCanceledException>(() => running).ConfigureAwait(false);
        Check.Equal(0, CountFiles(folder));
    }

    [Test]
    private static async Task Download_and_static_responses_handle_ranges_and_head(CancellationToken token)
    {
        using var folder = new TestFolder();
        var files = new Files(folder.Path);
        await File.WriteAllTextAsync(folder.File("download.jpg"), "abcdef", token).ConfigureAwait(false);
        var assets = new StaticFiles(typeof(FileTests).Assembly);
        using ServiceProvider services = new ServiceCollection().AddLogging().BuildServiceProvider();
        foreach ((IResult response, string type, string? disposition) in new (IResult, string, string?)[]
        {
            (files.Download("download.jpg", "a.html"), "image/jpeg", "attachment; filename=a.html.jpg; filename*=UTF-8''a.html.jpg"),
            (assets.Serve("asset.txt"), "text/plain", null),
        })
        {
            foreach (var row in new (string Method, string? Range, int Status, string Body, string? ContentRange)[]
            {
                ("GET", null, 200, "abcdef", null),
                ("GET", "bytes=1-3", 206, "bcd", "bytes 1-3/6"),
                ("GET", "bytes=-2", 206, "ef", "bytes 4-5/6"),
                ("GET", "bytes=8-9", 416, "", new ContentRangeHeaderValue(6).ToString()),
                ("HEAD", null, 200, "", null),
                ("POST", null, 405, "", null),
            })
            {
                using var body = new MemoryStream();
                var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
                context.Response.Body = body;
                context.Request.Method = row.Method;
                context.Request.Headers.Range = row.Range;
                await response.ExecuteAsync(context).ConfigureAwait(false);
                Check.Equal(row.Status, context.Response.StatusCode, row.Method);
                Check.Equal(row.Body, Encoding.ASCII.GetString(body.ToArray()));
                Check.Equal(row.ContentRange, (string?)context.Response.Headers.ContentRange);
                if (row.Status is 200 or 206)
                {
                    Check.Equal(type, context.Response.ContentType);
                    Check.Equal(disposition, (string?)context.Response.Headers.ContentDisposition);
                    Check.Equal("nosniff", (string?)context.Response.Headers.XContentTypeOptions);
                    Check.Equal("bytes", (string?)context.Response.Headers.AcceptRanges);
                }
            }
        }

        foreach (string name in new[] { "", "Download.jpg", "download.jpg", "ASSET.txt", "../asset.txt" })
        {
            var context = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
            context.Request.Method = "GET";
            await assets.Serve(name).ExecuteAsync(context).ConfigureAwait(false);
            Check.Equal(404, context.Response.StatusCode, name);
        }
    
        const long largeSize = 100L * 1024 * 1024;
        string largePath = folder.File("large.jpg");
        await using (FileStream largeFile = File.Create(largePath))
        {
            largeFile.SetLength(largeSize);
        }

        using var sink = new CountedDownload();
        var largeContext = new DefaultHttpContext { RequestServices = services, RequestAborted = token };
        largeContext.Request.Method = "GET";
        largeContext.Response.Body = sink;
        await files.Download("large.jpg").ExecuteAsync(largeContext).ConfigureAwait(false);
        Check.Equal(200, largeContext.Response.StatusCode);
        Check.Equal(largeSize, sink.Written);
        Check.True(sink.LargestWrite <= 65536, "The response was written in large blocks.");
    }

    private static IEnumerable<byte[]> HiddenInJpeg(byte[] photo)
    {
        byte[] secret = "GPS 51.5007 hidden"u8.ToArray();
        byte[] quantization = [0, .. new byte[64]];
        byte[] huffman = [0, 1, .. new byte[15], 7];
        foreach ((byte marker, byte[] good) in new (byte, byte[])[]
        {
            (0xdb, quantization), (0xc4, huffman), (0xcc, [0, 1]), (0xdd, [0, 4]),
        })
        {
            yield return ImageSamples.Jpeg([ImageSamples.Segment(marker, [.. good, .. secret])]);
            yield return ImageSamples.Jpeg([ImageSamples.Segment(marker, [])]);
        }

        yield return [.. photo[..2], .. ImageSamples.Segment(0xc0, [8, 0, 10, 0, 10, 1, 1, 0x11, 0, .. secret]), .. photo[15..]];
        yield return [.. photo[..15], .. ImageSamples.Segment(0xda, [1, 1, 0, 0, 63, 0, .. secret]), 5, 0xff, 0xd9];
    }

    private static IEnumerable<byte[]> HiddenInPng()
    {
        byte[] palette = ImageSamples.Chunk("PLTE", new byte[6]);
        byte[] gamma = ImageSamples.Chunk("gAMA", new byte[4]);
        yield return ImageSamples.Png(palette, palette);
        yield return ImageSamples.Png(gamma, gamma);
        foreach ((byte colour, int size) in new (byte, int)[] { (0, 6), (2, 26), (2, 2), (3, 3), (4, 2), (6, 6) })
        {
            byte[] picture = ImageSamples.Png(palette, ImageSamples.Chunk("tRNS", new byte[size]));
            picture[25] = colour;
            yield return picture;
        }
    }

    private static int CountFiles(TestFolder folder) =>
        Directory.GetFiles(folder.Path, "*", SearchOption.AllDirectories).Length;

    private static void SwapIn(string link, string target)
    {
        while (true)
        {
            try
            {
                File.Move(link, target, overwrite: true);
                return;
            }
            catch (Exception error) when (OperatingSystem.IsWindows() && error is IOException or UnauthorizedAccessException)
            {
                Thread.Yield();
            }
        }
    }

    private static async Task RefusedAsync(Func<Task> action, UploadFailure expected)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (UploadRefusedException error)
        {
            Check.Equal(expected, error.Failure);
            return;
        }

        Check.Fail("The upload was kept.");
    }

    private static async Task ExpectAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (T)
        {
            return;
        }

        Check.Fail("Expected " + typeof(T).Name);
    }
}
