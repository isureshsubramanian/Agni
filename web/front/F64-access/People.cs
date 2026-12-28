using System.Security.Cryptography;
using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;

namespace AgniWeb.Front;

internal sealed class People
{
    private readonly List<(TestPerson Person, byte[] Fingerprint)> known = [];

    public People(IReadOnlyList<TestPerson> people)
    {
        ArgumentNullException.ThrowIfNull(people);
        List<(string Name, string Key)> keys = [];
        foreach (TestPerson person in people)
        {
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            keys.Add((person.Name, key));
            known.Add((person, SHA256.HashData(Encoding.UTF8.GetBytes(key))));
        }

        Keys = keys;
    }

    public IReadOnlyList<(string Name, string Key)> Keys { get; }

    public TestPerson? Find(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        string header = request.Headers.Authorization.ToString();
        if (!header.StartsWith("Bearer ", StringComparison.Ordinal))
        {
            return null;
        }

        byte[] fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(header["Bearer ".Length..]));
        TestPerson? found = null;
        foreach ((TestPerson person, byte[] expected) in known)
        {
            found = CryptographicOperations.FixedTimeEquals(fingerprint, expected) ? person : found;
        }

        return found;
    }

    public static Refusal? Judge(SiteAddress address, TestPerson? person)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Access switch
        {
            SiteAddress.Everybody => null,
            _ when person is null => new Refusal(401, "Please sign in.", Events.NotSignedIn),
            SiteAddress.SignedIn => null,
            _ when person.Roles.Contains(address.Access, StringComparer.Ordinal) => null,
            _ => new Refusal(403, "You are not allowed to do this.", Events.NotAllowed),
        };
    }
}
