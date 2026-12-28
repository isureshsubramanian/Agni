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
                Question question = JsonSerializer.Deserialize(await Frame.ReadAsync(stream, Frame.Most, cancellationToken).ConfigureAwait(false), WireJson.Default.Question)!;
                Reply reply = await AnswerAsync(question, cancellationToken).ConfigureAwait(false);
                await Frame.WriteAsync(stream, JsonSerializer.SerializeToUtf8Bytes(reply, WireJson.Default.Reply), cancellationToken).ConfigureAwait(false);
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
            case "GET /hello":
                return new Reply(200, """{"greeting":"hello"}""");
            case "POST /echo":
                return new Reply(200, question.Body);
            case "GET /slow":
                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
                return new Reply(200, """{"greeting":"slow"}""");
            case "GET /end":
                Environment.Exit(70);
                return new Reply(500, "");
            case "GET /extra":
                return new Reply(200, """{"greeting":"hello","secret":"inside"}""");
            case "GET /staff":
                return new Reply(200, """{"greeting":"staff"}""");
            case "GET /who":
                return new Reply(200, $$"""{"greeting":"{{question.Person}}"}""");
            default:
                return new Reply(404, "");
        }
    }
}
