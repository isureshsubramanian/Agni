using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AgniWeb;

public static class Wire
{
    public const string PlaceName = "AGNIWEB_PLACE";
    public const string WordName = "AGNIWEB_WORD";

    private static readonly string[] Packed = ["agniweb-front.dll", "agniweb-front.runtimeconfig.json", "agniweb-front.deps.json", "AgniWeb.Core.dll", "AgniWatch.dll"];

    private static NetworkStream? stream;
    private static Question question = new("", "", "");

    public static async Task<bool> Open(string site)
    {
        string? place = Environment.GetEnvironmentVariable(PlaceName);
        string? word = Environment.GetEnvironmentVariable(WordName);
        Environment.SetEnvironmentVariable(PlaceName, null);
        Environment.SetEnvironmentVariable(WordName, null);
        if (place is null || word is null)
        {
            try
            {
                await RunFrontAsync(site, CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception problem) when (problem is IOException or InvalidOperationException or JsonException)
            {
                await Console.Error.WriteLineAsync($"Not started: {problem.Message}").ConfigureAwait(false);
                Environment.ExitCode = 1;
            }

            return false;
        }

        Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(place)).ConfigureAwait(false);
            stream = new NetworkStream(socket, ownsSocket: true);
        }
        catch (SocketException)
        {
            socket.Dispose();
            return false;
        }

        await Frame.WriteAsync(stream, Convert.FromHexString(word), CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    public static async Task<bool> Next()
    {
        if (stream is null)
        {
            return false;
        }

        try
        {
            byte[] content = await Frame.ReadAsync(stream, Frame.Most, CancellationToken.None).ConfigureAwait(false);
            question = JsonSerializer.Deserialize(content, WireJson.Default.Question) ?? throw new InvalidDataException("The front program sent nothing.");
            return true;
        }
        catch (IOException)
        {
            return false;
        }
    }

    public static string AskedAddress() => question.Address;

    public static string AskedPerson() => question.Person;

    public static string AskedBody() => question.Body;

    public static async Task Answer(long status, string body)
    {
        if (stream is null)
        {
            throw new InvalidOperationException("The website is not open.");
        }

        byte[] content = JsonSerializer.SerializeToUtf8Bytes(new Reply(checked((int)status), body), WireJson.Default.Reply);
        await Frame.WriteAsync(stream, content, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task RunFrontAsync(string siteText, CancellationToken cancellationToken)
    {
        Site site = JsonSerializer.Deserialize(siteText, WireJson.Default.Site) ?? throw new InvalidDataException("The site is empty.");
        string settingsFile = Path.Combine(Environment.CurrentDirectory, "web.settings");
        string settings = File.Exists(settingsFile) ? await File.ReadAllTextAsync(settingsFile, cancellationToken).ConfigureAwait(false) : "";
        string program = Environment.ProcessPath ?? throw new InvalidOperationException("The program does not know its own place.");
        string[] line = Environment.GetCommandLineArgs();
        bool byDotnet = Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase);
        StartOrder order = new(site, settings, Environment.CurrentDirectory, program, byDotnet ? line : line[1..]);

        if (!RuntimeFeature.IsDynamicCodeSupported)
        {
            await RunAsync(new ProcessStartInfo(FrontFile.Find(AppContext.BaseDirectory)), order, cancellationToken).ConfigureAwait(false);
            return;
        }

        string unpacked = Directory.CreateTempSubdirectory("agniweb-front-").FullName;
        try
        {
            await RunAsync(PackedFront(unpacked), order, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Directory.Delete(unpacked, recursive: true);
        }
    }

    private static async Task RunAsync(ProcessStartInfo start, StartOrder order, CancellationToken cancellationToken)
    {
        start.RedirectStandardInput = true;
        start.Environment["DOTNET_EnableDiagnostics"] = "0";
        using Process front = FrontFile.Start(start);
        try
        {
            await Frame.WriteAsync(front.StandardInput.BaseStream, JsonSerializer.SerializeToUtf8Bytes(order, WireJson.Default.StartOrder), cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            throw new IOException($"{FrontFile.Name} ended before it knew what to do. Build the website again and copy all its files.");
        }

        await front.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        Environment.ExitCode = front.ExitCode;
    }

    private static ProcessStartInfo PackedFront(string unpackInto)
    {
        foreach (string name in Packed)
        {
            using Stream packed = typeof(Wire).Assembly.GetManifestResourceStream(name) ?? throw new FileNotFoundException($"The library lacks its part {name}.");
            using FileStream file = new(Path.Combine(unpackInto, name), FileMode.CreateNew, FileAccess.Write);
            packed.CopyTo(file);
        }

        ProcessStartInfo start = new(FrontFile.Dotnet(RuntimeEnvironment.GetRuntimeDirectory()));
        start.ArgumentList.Add(Path.Combine(unpackInto, Packed[0]));
        return start;
    }
}
