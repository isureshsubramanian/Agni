using System.Net;
using AgniWatch.Switches;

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

        NetworkAddress network = NetworkAddress.Of(from);
        return new Visitor("", network.Wide, network.Number);
    }

    public override int GetHashCode() => HashCode.Combine(Person, Wide, Network);
}
