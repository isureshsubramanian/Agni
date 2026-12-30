using System.Net;
using System.Net.Sockets;
using System.Text;

namespace AgniWeb.Tests.Access;

internal sealed record RawAnswer(int Status, IReadOnlyList<(string Name, string Value)> Headers, string Body)
{
    public string Header(string name) => string.Join(" | ", Headers.Where(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(static one => one.Value));
}

internal static class Raw
{
    public static string Head(WebSite site, string method, string target, params string[] lines) =>
        string.Join("\r\n", [$"{method} {target} HTTP/1.1", .. lines.Any(static line => line.StartsWith("Host:", StringComparison.Ordinal)) ? [] : (string[])[$"Host: localhost:{site.Port}"], .. lines, "", ""]);

    public static string KeyLine(WebSite site, string person) => "Authorization: Bearer " + site.Keys[person];

    public static async Task<RawAnswer> AskAsync(WebSite site, string method, string target, CancellationToken cancellationToken, params string[] lines) =>
        await SendAsync(site, Head(site, method, target, [.. lines, "Connection: close"]), cancellationToken).ConfigureAwait(false);

    public static async Task<RawAnswer> SendAsync(WebSite site, string text, CancellationToken cancellationToken)
    {
        using Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, site.Port), cancellationToken).ConfigureAwait(false);
        await using NetworkStream stream = new(socket);
        await stream.WriteAsync(Encoding.Latin1.GetBytes(text), cancellationToken).ConfigureAwait(false);
        using MemoryStream all = new();
        await stream.CopyToAsync(all, cancellationToken).ConfigureAwait(false);
        return Parse(Encoding.UTF8.GetString(all.ToArray()));
    }

    private static RawAnswer Parse(string text)
    {
        string[] parts = text.Split("\r\n\r\n", 2);
        string[] lines = parts[0].Split("\r\n");
        return new RawAnswer(
            int.Parse(lines[0].Split(' ')[1], System.Globalization.CultureInfo.InvariantCulture),
            [.. lines[1..].Select(static line => (line.Split(':', 2)[0], line.Split(':', 2)[1].Trim()))],
            parts[1]);
    }
}
