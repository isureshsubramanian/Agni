using System.Net;

namespace Agni.Web.Access;

internal readonly record struct PasswordOwner(string Name, bool Known)
{
    internal static PasswordOwner Visitor(IPAddress? network) => new(PasswordAttemptKeys.NetworkName(network), Known: false);

    internal static PasswordOwner Person(string name) => new(name, Known: true);
}
