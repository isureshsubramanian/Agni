using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Agni.Web.Tests.Server;

internal static partial class RawClient
{
    public const string Site = "shop.example.com";

    public const string Second = "GET / HTTP/1.1\r\nHost: shop.example.com\r\n\r\n";

    public static string Request(string method, string address, string headers = "", string body = "", string host = Site, string? type = null)
    {
        string typeLine = type is null ? string.Empty : "Content-Type: " + type + "\r\n";
        string lengthLine = body.Length > 0 ? "Content-Length: " + Encoding.Latin1.GetByteCount(body).ToString(CultureInfo.InvariantCulture) + "\r\n" : string.Empty;
        return method + " " + address + " HTTP/1.1\r\nHost: " + host + "\r\nConnection: close\r\n" + typeLine + lengthLine + headers + "\r\n" + body;
    }

    public static async Task<RawAnswer> SendAsync(int port, string text, int milliseconds = 5000, CancellationToken cancellationToken = default)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);
        NetworkStream stream = client.GetStream();
        var received = new StringBuilder();
        bool closed = false;
        var watch = Stopwatch.StartNew();
        bool keepsOpen = !text.Contains("Connection: close", StringComparison.Ordinal);
        Task sending = SendAllAsync(stream, Encoding.Latin1.GetBytes(text), cancellationToken);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(milliseconds);
        try
        {
            byte[] buffer = new byte[65536];
            while (true)
            {
                int count = await stream.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    closed = true;
                    break;
                }

                received.Append(Encoding.Latin1.GetString(buffer, 0, count));
                if (keepsOpen && received.ToString().Contains("SECOND", StringComparison.Ordinal))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        catch (IOException)
        {
            closed = true;
        }

        client.Close();
        await sending.ConfigureAwait(false);
        string all = received.ToString();
        int[] codes = [.. StatusLine().Matches(all).Select(static match => int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture))];
        return new RawAnswer(codes, closed, all, watch.ElapsedMilliseconds);
    }

    private static async Task SendAllAsync(NetworkStream stream, byte[] data, CancellationToken cancellationToken)
    {
        try
        {
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception problem) when (problem is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
    }

    [GeneratedRegex(@"HTTP/1\.1 (\d+)")]
    private static partial Regex StatusLine();
}
