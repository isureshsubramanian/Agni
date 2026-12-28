using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using AgniWatch;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace AgniWeb.Front;

internal sealed class People
{
    private const string Scheme = "Bearer ";
    private const int KeyBytes = 32;

    private readonly List<(TestPerson Person, byte[] Fingerprint)> known = [];

    public People(IReadOnlyList<TestPerson> people)
    {
        ArgumentNullException.ThrowIfNull(people);
        List<(string Name, string Key)> keys = [];
        foreach (TestPerson person in people)
        {
            string key = Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyBytes));
            keys.Add((person.Name, key));
            known.Add((person, Fingerprint(key)));
        }

        Keys = keys;
    }

    public IReadOnlyList<(string Name, string Key)> Keys { get; }

    public TestPerson? Find(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (GivenKey(request.Headers.Authorization) is not { } key)
        {
            return null;
        }

        byte[] fingerprint = Fingerprint(key);
        TestPerson? found = null;
        foreach ((TestPerson person, byte[] expected) in known)
        {
            found = CryptographicOperations.FixedTimeEquals(fingerprint, expected) ? person : found;
        }

        return found;
    }

    public string NumberOf(TestPerson? person)
    {
        int place = known.FindIndex(one => ReferenceEquals(one.Person, person));
        return place < 0 ? "" : string.Create(CultureInfo.InvariantCulture, $"person {place + 1}");
    }

    public static Refusal? JudgeKey(HttpRequest request, TestPerson? person)
    {
        ArgumentNullException.ThrowIfNull(request);
        return person is null && request.Headers.ContainsKey("Authorization")
            ? new Refusal(401, "The key is not right.", Events.NotSignedIn, "wrong key")
            : null;
    }

    public static Refusal? Judge(SiteAddress address, TestPerson? person)
    {
        ArgumentNullException.ThrowIfNull(address);
        return address.Access switch
        {
            SiteAddress.Everybody => null,
            _ when person is null => new Refusal(401, "Please sign in.", Events.NotSignedIn, "no key"),
            SiteAddress.SignedIn => null,
            _ when person.Roles.Contains(address.Access, StringComparer.Ordinal) => null,
            _ => new Refusal(403, "You are not allowed to do this.", Events.NotAllowed, "the role is missing"),
        };
    }

    private static string? GivenKey(StringValues headers)
    {
        if (headers.Count != 1 || headers[0] is not { } header || !header.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string key = header[Scheme.Length..];
        return key.Length == KeyBytes * 2 && key.All(char.IsAsciiHexDigitUpper) ? key : null;
    }

    private static byte[] Fingerprint(string key) => SHA256.HashData(Encoding.ASCII.GetBytes(key));
}
