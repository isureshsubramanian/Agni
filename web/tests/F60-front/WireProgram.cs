extern alias wire;

using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text.Json;
using Agni.TestRunner;
using RealWire = wire::AgniWeb.Wire;

namespace AgniWeb.Tests.Front;

internal static class WireProgram
{
    public const int People = 100;
    public const int AnswerBytes = 1024;

    private const string EmptyGreeting = """{"greeting":""}""";
    private static readonly Field[] Greeting = [new("greeting", Field.TextKind, 0, 200, false)];
    private static readonly Field[] LongGreeting = [new("greeting", Field.TextKind, 0, AnswerBytes + 1, false)];
    private static readonly Field[] Value = [new("value", Field.TextKind, 1, 100, false)];

    public static Site Site { get; } = new(
        0,
        [
            .. new[] { "/hello", "/slow", "/end", "/hang", "/size", "/less", "/json", "/tag", "/status", "/twice", "/after" }
                .Select(static path => new SiteAddress("GET", path, SiteAddress.Everybody, [], Greeting, 0)),
            .. new[] { "/wire-large", "/answer-at", "/answer-over" }
                .Select(static path => new SiteAddress("GET", path, SiteAddress.Everybody, [], LongGreeting, 0)),
            new("POST", "/echo", SiteAddress.SignedIn, Value, Value, 10_000),
        ],
        [.. Enumerable.Range(0, People).Select(static i => new TestPerson(string.Create(CultureInfo.InvariantCulture, $"p{i}"), []))]);

    public static async Task<int> RunAsync(string mode, CancellationToken cancellationToken)
    {
        bool isCopy = Environment.GetEnvironmentVariable(RealWire.PlaceName) is not null;
        if (isCopy)
        {
            await File.WriteAllTextAsync(string.Create(CultureInfo.InvariantCulture, $"copy-{Environment.ProcessId}"), "", cancellationToken).ConfigureAwait(false);
        }

        switch (mode)
        {
            case "end" when isCopy:
                return 3;
            case "late" when isCopy:
                await Task.Delay(2500, cancellationToken).ConfigureAwait(false);
                break;
            case "words" when isCopy:
                await WordAttack.RunAsync(cancellationToken).ConfigureAwait(false);
                break;
            case "raw" when isCopy:
                return await RawCopy.RunAsync(cancellationToken).ConfigureAwait(false);
        }

        if (await RealWire.Open(JsonSerializer.Serialize(Site, WireJson.Default.Site)).ConfigureAwait(false))
        {
            while (await RealWire.Next().ConfigureAwait(false))
            {
                await AnswerAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        return Environment.ExitCode;
    }

    public static string GreetingOfSize(int bytes) => EmptyGreeting.Insert(EmptyGreeting.Length - 2, new string('a', bytes - EmptyGreeting.Length));

    private static async Task AnswerAsync(CancellationToken cancellationToken)
    {
        switch (RealWire.AskedAddress())
        {
            case "POST /echo":
                await RealWire.Answer(200, RealWire.AskedBody()).ConfigureAwait(false);
                break;
            case "GET /slow":
                await Task.Delay(2000, cancellationToken).ConfigureAwait(false);
                await RealWire.Answer(200, """{"greeting":"slow"}""").ConfigureAwait(false);
                break;
            case "GET /end":
                Environment.Exit(70);
                break;
            case "GET /hang":
                SpinWait.SpinUntil(static () => false);
                break;
            case "GET /wire-large":
                int overhead = JsonSerializer.SerializeToUtf8Bytes(new Reply(200, EmptyGreeting), WireJson.Default.Reply).Length - EmptyGreeting.Length;
                await RealWire.Answer(200, GreetingOfSize(Frame.Most - TaggedFrame.TagBytes - overhead + 1)).ConfigureAwait(false);
                break;
            case "GET /answer-at":
                await RealWire.Answer(200, GreetingOfSize(AnswerBytes)).ConfigureAwait(false);
                break;
            case "GET /answer-over":
                await RealWire.Answer(200, GreetingOfSize(AnswerBytes + 1)).ConfigureAwait(false);
                break;
            case "GET /twice":
                await RealWire.Answer(200, """{"greeting":"first"}""").ConfigureAwait(false);
                await RealWire.Answer(200, """{"greeting":"second"}""").ConfigureAwait(false);
                break;
            case "GET /after":
                await RealWire.Answer(200, """{"greeting":"after"}""").ConfigureAwait(false);
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
                break;
            case "GET /status":
                return;
            default:
                await RealWire.Answer(200, """{"greeting":"hello"}""").ConfigureAwait(false);
                break;
        }
    }
}
