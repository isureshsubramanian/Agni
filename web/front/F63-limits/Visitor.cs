using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;

namespace AgniWeb.Front;

internal readonly record struct Visitor(string Person, bool Wide, ulong Network)
{
    public bool IsPerson => Person.Length > 0;

    public static Visitor Of(IPAddress? from, string person) => person.Length > 0 ? new Visitor(person, false, 0) : Of(from);

    public static Visitor Of(IPAddress? from)
    {
        if (from is null)
        {
            return new Visitor("", false, ulong.MaxValue);
        }

        IPAddress address = from.IsIPv4MappedToIPv6 ? from.MapToIPv4() : from;
        Span<byte> bytes = stackalloc byte[16];
        bytes.Clear();
        address.TryWriteBytes(bytes, out _);
        return address.AddressFamily == AddressFamily.InterNetwork
            ? new Visitor("", false, BinaryPrimitives.ReadUInt32BigEndian(bytes))
            : new Visitor("", true, BinaryPrimitives.ReadUInt64BigEndian(bytes));
    }

    public override int GetHashCode() => HashCode.Combine(Person, Wide, Network);
}
