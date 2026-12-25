using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Emit;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Web.Tests.FilesRoutes;

internal sealed class FileRouteKit : IAsyncDisposable
{
    public static readonly string Slashes = new('/', 2);

    public static readonly string Calls = "https:" + Slashes + "help.example.com";

    public static string Written(string source) => source.Replace("INTENT", Slashes, StringComparison.Ordinal).Replace("SLASHES", Slashes, StringComparison.Ordinal);

    public const string Session = "5e55105e55105e55105e55105e55105e55105e55105e55105e55105e55105e55";

    private readonly TaskCompletionSource _stop = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly MemoryStream _log = new();
    private Task _serving = Task.CompletedTask;

    private FileRouteKit(string folder, Assembly program, CoreProgram lowered)
    {
        Folder = folder;
        Program = program;
        Lowered = lowered;
    }

    public string Folder { get; }

    public Assembly Program { get; }

    public CoreProgram Lowered { get; }

    public string Files => Path.Combine(Folder, "kept");

    public string Uploads => Path.Combine(Folder, "uploads");

    public HttpClient Client { get; private set; } = new();

    public string Log
    {
        get
        {
            lock (_log)
            {
                return Encoding.UTF8.GetString(_log.ToArray());
            }
        }
    }

    public static string Root => ProcessRun.DotnetRoot() ?? throw new CheckFailedException("The .NET folder of this machine was not found.");

    public static string Sample(string name)
    {
        using Stream stream = typeof(FileRouteKit).Assembly.GetManifestResourceStream("F55-routes/" + name + ".agni")
            ?? throw new CheckFailedException("The sample " + name + ".agni is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static TargetProfile Profile(string folder) => TargetProfiles.Default.WithWeb([Calls]).WithSiteFolder(folder);

    public static string NewFolder(string name)
    {
        string root = FeatureMap.FindRepositoryRoot(AppContext.BaseDirectory)!;
        return Directory.CreateDirectory(Path.Combine(root, "artifacts", "web-file-route-tests", name + "-" + Guid.NewGuid().ToString("N"))).FullName;
    }

    public static void Site(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "site", "css"));
        Directory.CreateDirectory(Path.Combine(folder, "private"));
        File.WriteAllText(Path.Combine(folder, "site", "thanks.html"), "<p>thanks</p>");
        File.WriteAllText(Path.Combine(folder, "site", "css", "app.css"), "body { color: black; }");
        File.WriteAllText(Path.Combine(folder, "site", "notes.txt"), "0123456789");
        File.WriteAllText(Path.Combine(folder, "site", ".secret"), "hidden");
        File.WriteAllText(Path.Combine(folder, "private", "list.txt"), "staff only");
    }

    public static async Task<CheckedFile> CheckAsync(string folder, string source, CancellationToken cancellationToken)
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "shop.agni"), source, cancellationToken).ConfigureAwait(false);
        return await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile(Path.Combine(folder, "shop.agni"), source)), Profile(folder), Root, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<FileRouteKit> CompileAsync(string name, string source, CancellationToken cancellationToken, Action<string>? prepare = null)
    {
        string folder = NewFolder(name);
        (prepare ?? Site)(folder);
        string path = Path.Combine(folder, name + ".agni");
        CompileResult result = await AgniCompiler.CompileAsync(source, path, Path.Combine(folder, "bin"), Profile(folder),
            new CompileOptions { RuntimeLibraryPath = typeof(CheckedInt).Assembly.Location }, Root, cancellationToken).ConfigureAwait(false);
        Check.True(result.Succeeded, DiagnosticText.Format([.. result.Diagnostics]) + string.Join("\n", result.Problems));
        CheckedFile file = await ForeignCheck.CheckAsync(Parser.Parse(new SourceFile(path, source)), Profile(folder), Root, cancellationToken).ConfigureAwait(false);
        return new FileRouteKit(folder, Assembly.LoadFrom(result.Files!.ProgramPath), CoreLowering.Lower(file));
    }

    public Type Entry => Program.GetTypes().Single(static type => type.Name == "$web");

    public async Task StartAsync(CancellationToken cancellationToken, bool withFiles = true)
    {
        Directory.CreateDirectory(Files);
        Directory.CreateDirectory(Uploads);
        var said = new StringWriter();
        var stream = new SharedLog(_log);
        _serving = WebSite.ServeAsync(Entry, null, null, log => Settings(log, withFiles), TextWriter.Synchronized(said), stream, _stop.Task, cancellationToken);
        while (!said.ToString().Contains("Listening on ", StringComparison.Ordinal) && !_serving.IsCompleted)
        {
            await Task.Delay(20, cancellationToken).ConfigureAwait(false);
        }

        if (_serving.IsCompleted)
        {
            await _serving.ConfigureAwait(false);
        }

        Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(said.ToString().Trim()["Listening on ".Length..]) };
    }

    public async Task<(int Status, string Shown)> AskAsync(string method, string path, CancellationToken cancellationToken, byte[]? body = null, string? type = null,
        IReadOnlyDictionary<string, string>? headers = null)
    {
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (body is not null)
        {
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(type ?? "image/png");
        }

        foreach ((string name, string value) in headers ?? new Dictionary<string, string>())
        {
            if (name.StartsWith("Content-", StringComparison.Ordinal))
            {
                request.Content?.Headers.TryAddWithoutValidation(name, value);
            }
            else
            {
                request.Headers.TryAddWithoutValidation(name, value);
            }
        }

        using HttpResponseMessage answer = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        return ((int)answer.StatusCode, await ShownAsync(answer, cancellationToken).ConfigureAwait(false));
    }

    public static async Task<string> ShownAsync(HttpResponseMessage answer, CancellationToken cancellationToken)
    {
        var shown = new StringBuilder();
        foreach (KeyValuePair<string, IEnumerable<string>> header in answer.Headers.Concat(answer.Content.Headers))
        {
            shown.Append(header.Key).Append(": ").AppendLine(string.Join(", ", header.Value));
        }

        shown.Append(await answer.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        return shown.ToString();
    }

    public async Task<string> StopAsync()
    {
        _stop.TrySetResult();
        await _serving.ConfigureAwait(false);
        return Log;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        _stop.TrySetResult();
        try
        {
            await _serving.ConfigureAwait(false);
        }
        catch (InvalidOperationException)
        {
        }

        FileRoutes.Use(null);
        try
        {
            Directory.Delete(Folder, recursive: true);
        }
        catch (UnauthorizedAccessException) when (OperatingSystem.IsWindows())
        {
        }
    }

    private WebServerSettings Settings(IRequestLog log, bool withFiles) => new()
    {
        SiteNames = [WebSettingNames.ThisComputerName],
        Log = log,
        Endpoints = [new WebEndpoint(new IPEndPoint(IPAddress.Loopback, 0))],
        UploadFolder = Uploads,
        FilesFolder = withFiles ? Files : null,
        WhoIsAsking = new OnePerson(),
    };

    private sealed class OnePerson : IWhoIsAsking
    {
        public ValueTask<PersonSession?> FindSessionAsync(string sessionNumber, CancellationToken cancellationToken) =>
            ValueTask.FromResult(string.Equals(sessionNumber, Session, StringComparison.Ordinal)
                ? new PersonSession("pat", [], DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, Device: false)
                : null);

        public ValueTask<ProgramKey?> FindKeyAsync(string key, CancellationToken cancellationToken) => ValueTask.FromResult<ProgramKey?>(null);
    }

    private sealed class SharedLog(MemoryStream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            lock (inner)
            {
                inner.Write(buffer, offset, count);
            }
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            Write(buffer, offset, count);
            return Task.CompletedTask;
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            lock (inner)
            {
                inner.Write(buffer.Span);
            }

            return ValueTask.CompletedTask;
        }
    }
}
