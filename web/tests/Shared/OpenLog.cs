using System.Net;
using System.Net.Sockets;

namespace AgniWeb.Tests;

internal static class OpenLog
{
    public static string Text(string path)
    {
        using FileStream file = new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using StreamReader reader = new(file);
        return reader.ReadToEnd();
    }

    public static string[] Lines(string path) => Text(path).Split('\n') is [.. string[] lines, ""] ? lines : Text(path).Split('\n');
}

internal static class Loopback
{
    public static SocketsHttpHandler Handler() => new()
    {
        MaxConnectionsPerServer = 1000,
        ConnectCallback = static async (context, cancellationToken) =>
        {
            Socket socket = new(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await socket.ConnectAsync(IPAddress.Loopback, context.DnsEndPoint.Port, cancellationToken);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    };
}

internal static class PrivateTestFolder
{
    public static string Create(string prefix)
    {
        if (!OperatingSystem.IsWindows())
        {
            return Directory.CreateTempSubdirectory(prefix).FullName;
        }

        string place = Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N")[..12]);
        AgniWatch.WindowsLogRights.CreateFolder(place);
        return place;
    }
}
