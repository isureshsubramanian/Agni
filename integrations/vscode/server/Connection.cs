using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agni.LanguageServer;

internal sealed class Connection(Stream input, Stream output) : IDisposable
{
    private const string LengthHeader = "Content-Length:";

    private const int LargestMessage = 64 * 1024 * 1024;

    private const int LongestHeader = 8 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly BufferedStream _input = new(input);

    private readonly SemaphoreSlim _writing = new(1, 1);

    private long _nextRequest;

    public async Task<JsonDocument?> ReadAsync(CancellationToken cancellationToken)
    {
        int length = -1;
        while (true)
        {
            string? line = await ReadHeaderLineAsync(cancellationToken).ConfigureAwait(false);
            if (line is null)
            {
                return null;
            }

            if (line.Length == 0)
            {
                if (length < 0)
                {
                    throw new InvalidDataException("A message has no Content-Length header.");
                }

                break;
            }

            if (line.StartsWith(LengthHeader, StringComparison.OrdinalIgnoreCase)
                && (!int.TryParse(line.AsSpan(LengthHeader.Length).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out length) || length > LargestMessage))
            {
                throw new InvalidDataException("A message has a Content-Length that cannot be used.");
            }
        }

        byte[] body = new byte[length];
        await _input.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return JsonDocument.Parse(body);
    }

    public Task NotifyAsync(string method, object parameters, CancellationToken cancellationToken) =>
        WriteAsync(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["method"] = method, ["params"] = parameters }, cancellationToken);

    public Task RequestAsync(string method, CancellationToken cancellationToken) =>
        WriteAsync(new Dictionary<string, object?>
        {
            ["jsonrpc"] = "2.0",
            ["id"] = "agni-" + Interlocked.Increment(ref _nextRequest).ToString(CultureInfo.InvariantCulture),
            ["method"] = method,
        }, cancellationToken);

    public Task ReplyAsync(JsonElement id, object? result, CancellationToken cancellationToken) =>
        WriteAsync(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }, cancellationToken);

    public Task FailAsync(JsonElement id, int code, string message, CancellationToken cancellationToken) =>
        WriteAsync(new Dictionary<string, object?> { ["jsonrpc"] = "2.0", ["id"] = id, ["error"] = new { code, message } }, cancellationToken);

    public void Dispose()
    {
        _input.Dispose();
        _writing.Dispose();
    }

    private async Task WriteAsync(Dictionary<string, object?> message, CancellationToken cancellationToken)
    {
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        byte[] header = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{LengthHeader} {body.Length}\r\n\r\n"));
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await output.WriteAsync(header, CancellationToken.None).ConfigureAwait(false);
            await output.WriteAsync(body, CancellationToken.None).ConfigureAwait(false);
            await output.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _writing.Release();
        }
    }

    private async Task<string?> ReadHeaderLineAsync(CancellationToken cancellationToken)
    {
        var line = new StringBuilder();
        byte[] one = new byte[1];
        while (await _input.ReadAsync(one, cancellationToken).ConfigureAwait(false) == 1)
        {
            if (one[0] == '\n')
            {
                return line.ToString().TrimEnd('\r');
            }

            if (line.Length == LongestHeader)
            {
                throw new InvalidDataException("A message header is too long.");
            }

            line.Append((char)one[0]);
        }

        return null;
    }
}
