using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AgniWeb.Tests.Front;

internal static class RawCopy
{
    private const string Hello = """{"status":200,"body":"{\"greeting\":\"hello\"}"}""";

    public static async Task<int> RunAsync(CancellationToken cancellationToken)
    {
        await using NetworkStream stream = await WordAttack.ConnectAsync(Environment.GetEnvironmentVariable("AGNIWEB_PLACE")!, cancellationToken).ConfigureAwait(false);
        await Frame.WriteAsync(stream, Convert.FromHexString(Environment.GetEnvironmentVariable("AGNIWEB_WORD")!), cancellationToken).ConfigureAwait(false);
        try
        {
            while (true)
            {
                (ReadOnlyMemory<byte> tag, ReadOnlyMemory<byte> content) = await TaggedFrame.ReadAsync(stream, cancellationToken).ConfigureAwait(false);
                await AnswerAsync(stream, tag, JsonSerializer.Deserialize(content.Span, WireJson.Default.Question)!.Address, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            return 0;
        }
    }

    private static async Task AnswerAsync(NetworkStream stream, ReadOnlyMemory<byte> tag, string address, CancellationToken cancellationToken)
    {
        byte[] head = new byte[4];
        switch (address)
        {
            case "GET /size":
                BinaryPrimitives.WriteInt32LittleEndian(head, int.MaxValue);
                await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
                return;
            case "GET /less":
                BinaryPrimitives.WriteInt32LittleEndian(head, -1);
                await stream.WriteAsync(head, cancellationToken).ConfigureAwait(false);
                return;
            case "GET /tag":
                await TaggedFrame.WriteAsync(stream, new byte[TaggedFrame.TagBytes], Encoding.UTF8.GetBytes(Hello), cancellationToken).ConfigureAwait(false);
                return;
            case "GET /twice":
                await TaggedFrame.WriteAsync(stream, tag, Encoding.UTF8.GetBytes(Hello), cancellationToken).ConfigureAwait(false);
                await TaggedFrame.WriteAsync(stream, tag, Encoding.UTF8.GetBytes(Hello.Replace("hello", "another", StringComparison.Ordinal)), cancellationToken).ConfigureAwait(false);
                return;
            default:
                string text = address switch { "GET /json" => "{{{", "GET /status" => Hello.Replace("200", "99999", StringComparison.Ordinal), _ => Hello };
                await TaggedFrame.WriteAsync(stream, tag, Encoding.UTF8.GetBytes(text), cancellationToken).ConfigureAwait(false);
                return;
        }
    }
}
