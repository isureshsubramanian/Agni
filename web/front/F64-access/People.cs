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
    private readonly List<(string Name, byte[] Fingerprint)> trapKeys = [];

    public People(IReadOnlyList<TestPerson> people, IReadOnlyList<TrapEntry>? traps = null, Func<string>? makeKey = null)
    {
        ArgumentNullException.ThrowIfNull(people);
        List<(string Name, string Key)> keys = [];
        foreach (TestPerson person in people)
        {
            string key = makeKey?.Invoke() ?? Convert.ToHexString(RandomNumberGenerator.GetBytes(KeyBytes));
            keys.Add((person.Name, key));
            known.Add((person, Fingerprint(key)));
        }

        foreach (TrapEntry trap in traps ?? [])
        {
            trapKeys.Add((trap.Name, Convert.FromHexString(trap.Fingerprint)));
        }

        bool collision = false;
        foreach ((_, byte[] personFingerprint) in known)
        {
            foreach ((_, byte[] trapFingerprint) in trapKeys)
            {
                collision |= CryptographicOperations.FixedTimeEquals(personFingerprint, trapFingerprint);
            }
        }

        if (collision)
        {
            TrapProblem = "A generated key matched a trap key. Start the website again.";
        }

        Keys = keys;
    }

    public IReadOnlyList<(string Name, string Key)> Keys { get; }

    public string? TrapProblem { get; }

    public TestPerson? Find(HttpRequest request) => Check(request).Person;

    public (TestPerson? Person, string? Trap) Check(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (GivenKey(request.Headers.Authorization) is not { } key)
        {
            return (null, null);
        }

        byte[] fingerprint = Fingerprint(key);
        TestPerson? found = null;
        foreach ((TestPerson person, byte[] expected) in known)
        {
            found = CryptographicOperations.FixedTimeEquals(fingerprint, expected) ? person : found;
        }

        string? trap = null;
        foreach ((string name, byte[] expected) in trapKeys)
        {
            trap = CryptographicOperations.FixedTimeEquals(fingerprint, expected) ? name : trap;
        }

        return trap is not null ? (null, trap) : (found, null);
    }

    public string NumberOf(TestPerson? person)
    {
        string place = PlaceOf(person);
        return place.Length == 0 ? "" : "person " + place;
    }

    public string PlaceOf(TestPerson? person)
    {
        int place = known.FindIndex(one => ReferenceEquals(one.Person, person));
        return place < 0 ? "" : (place + 1).ToString(CultureInfo.InvariantCulture);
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
