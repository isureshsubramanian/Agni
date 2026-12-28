using System.Buffers.Binary;
using System.Net.Sockets;

namespace AgniWeb.Front;

internal readonly record struct Peer(int Process, uint User)
{
    private const int LinuxLevel = 1;
    private const int LinuxBoth = 17;
    private const int MacLevel = 0;
    private const int MacUser = 1;
    private const int MacProcess = 2;

    public static bool CanTell => OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    public static Peer Of(Socket socket)
    {
        if (OperatingSystem.IsLinux())
        {
            byte[] both = Read(socket, LinuxLevel, LinuxBoth, 12);
            return new Peer(BinaryPrimitives.ReadInt32LittleEndian(both), BinaryPrimitives.ReadUInt32LittleEndian(both.AsSpan(4)));
        }

        byte[] process = Read(socket, MacLevel, MacProcess, 4);
        byte[] user = Read(socket, MacLevel, MacUser, 8);
        return new Peer(BinaryPrimitives.ReadInt32LittleEndian(process), BinaryPrimitives.ReadUInt32LittleEndian(user.AsSpan(4)));
    }

    private static byte[] Read(Socket socket, int level, int name, int least)
    {
        byte[] value = new byte[128];
        int length = socket.GetRawSocketOption(level, name, value);
        return length >= least ? value : throw new InvalidDataException("The other side could not be told.");
    }
}
