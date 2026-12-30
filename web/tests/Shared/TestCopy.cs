using System.Net.Sockets;
using System.Text.Json;

namespace AgniWeb.Tests;

internal static class TestCopy
{
    public static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        string place = Environment.GetEnvironmentVariable("AGNIWEB_PLACE") ?? throw new InvalidOperationException("No place was given.");
        string word = Environment.GetEnvironmentVariable("AGNIWEB_WORD") ?? throw new InvalidOperationException("No word was given.");
        using Socket socket = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        await socket.ConnectAsync(new UnixDomainSocketEndPoint(place), cancellationToken).ConfigureAwait(false);
        using NetworkStream stream = new(socket);
        await Frame.WriteAsync(stream, Convert.FromHexString(word), cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                (ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                Question question = JsonSerializer.Deserialize(content.Span, WireJson.Default.Question)!;
                Reply reply = await AnswerAsync(question, cancellationToken).ConfigureAwait(false);
                await TaggedFrame.WriteAsync(stream, tag, JsonSerializer.SerializeToUtf8Bytes(reply, WireJson.Default.Reply), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static async Task<Reply> AnswerAsync(Question question, CancellationToken cancellationToken)
    {
        switch (question.Address)
        {
            case "":
                return new Reply(200, "");
            case "GET /hello":
                return new Reply(200, """{"greeting":"hello"}""");
            case "GET /entry/{id}":
                return new Reply(200, question.Body);
            case "POST /echo":
                return new Reply(200, question.Body);
            case "GET /slow":
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                return new Reply(200, """{"greeting":"slow"}""");
            case "POST /slow":
                await Task.Delay(3000, cancellationToken).ConfigureAwait(false);
                return new Reply(200, """{"greeting":"slow"}""");
            case "GET /end":
                Environment.Exit(70);
                return new Reply(500, "");
            case "GET /extra":
                return new Reply(200, """{"greeting":"hello","secret":"inside"}""");
            case "GET /data-nonsense":
                return new Reply(200, "inside");
            case "GET /data-large":
                return new Reply(200, "{\"greeting\":\"hello\",\"extra\":\"" + new string('x', 1_048_577) + "\"}");
            case "GET /data-escaped-large":
                return new Reply(200, "{\"greeting\":\"" + string.Concat(Enumerable.Repeat("🌍", 100_000)) + "\"}");
            case "GET /data-bad-status":
                return new Reply(199, """{"greeting":"inside"}""");
            case "GET /data-high-status":
                return new Reply(501, """{"greeting":"inside"}""");
            case "GET /data-partial":
                return new Reply(206, """{"greeting":"inside"}""");
            case "GET /data-undefined":
                return new Reply(299, """{"greeting":"inside"}""");
            case "GET /data-no-content":
            case "GET /data-empty":
                return new Reply(204, """{"greeting":"inside"}""");
            case "GET /data-refused":
                return new Reply(422, """{"greeting":"inside"}""");
            case "GET /staff":
                return new Reply(200, """{"greeting":"staff"}""");
            case "GET /who":
                return new Reply(200, $$"""{"greeting":"{{question.Person}}"}""");
            default:
                return new Reply(404, "");
        }
    }
}
