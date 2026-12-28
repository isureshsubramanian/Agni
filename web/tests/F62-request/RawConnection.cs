using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Agni.TestRunner;

namespace AgniWeb.Tests.Request;

internal sealed record RawReply(int Status, Dictionary<string, string> Headers, string Body);

internal sealed class RawConnection(Socket socket) : IDisposable
{
    private readonly NetworkStream stream = new(socket, ownsSocket: true);
    private StreamReader? reader;

    public static async Task<RawConnection> OpenAsync(int port, CancellationToken cancellationToken)
    {
        Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, port), cancellationToken);
            return new RawConnection(socket);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public ValueTask SendAsync(string request, CancellationToken cancellationToken) =>
        stream.WriteAsync(Encoding.UTF8.GetBytes(request), cancellationToken);

    public async Task<RawReply> ReadAsync(CancellationToken cancellationToken, bool noBody = false)
    {
        reader ??= new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        string? line = await reader.ReadLineAsync(deadline.Token);
        Check.True(line?.StartsWith("HTTP/1.1 ", StringComparison.Ordinal) == true, $"Unexpected response line '{line}'");
        int status = int.Parse(line.AsSpan(9, 3), CultureInfo.InvariantCulture);
        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        while ((line = await reader.ReadLineAsync(deadline.Token)) is { Length: > 0 })
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            headers[line[..colon]] = line[(colon + 1)..].Trim();
        }

        Check.Equal("", line);
        if (noBody || !headers.TryGetValue("Content-Length", out string? length))
        {
            return new RawReply(status, headers, "");
        }

        char[] body = new char[int.Parse(length, CultureInfo.InvariantCulture)];
        Check.Equal(body.Length, await reader.ReadBlockAsync(body, deadline.Token));
        return new RawReply(status, headers, new string(body));
    }

    public async Task<byte[]> ReadBytesToCloseAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        using MemoryStream bytes = new();
        await stream.CopyToAsync(bytes, deadline.Token);
        return bytes.ToArray();
    }

    public async Task<string> ReadRemainingAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        return await reader!.ReadToEndAsync(deadline.Token);
    }

    public void Dispose()
    {
        reader?.Dispose();
        stream.Dispose();
    }
}
