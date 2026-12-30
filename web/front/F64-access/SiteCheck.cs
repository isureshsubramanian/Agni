using System.Globalization;
using AgniWatch.Addresses;

namespace AgniWeb.Front;

internal static class SiteCheck
{
    private const int MostAddresses = 1_000;
    private const int LongestName = 100;

    private static readonly string[] Kinds = [Field.TextKind, Field.NumberKind, Field.YesNoKind];

    public static IReadOnlyList<string> Judge(Site site, Settings settings)
    {
        ArgumentNullException.ThrowIfNull(site);
        ArgumentNullException.ThrowIfNull(settings);
        return site.Addresses.Count > MostAddresses
            ? ["The website has more than 1,000 addresses."]
            : site.Addresses.Count == 0 ? ["The website has no address."]
            : [.. PortProblems(site.Port), .. PeopleProblems(site.People), .. AddressProblems(site, settings)];
    }

    private static readonly int[] RefusedByBrowsers =
        [1719, 1720, 1723, 2049, 3659, 4045, 4190, 5060, 5061, 6000, 6566, 6665, 6666, 6667, 6668, 6669, 6679, 6697, 10_080];

    private static IEnumerable<string> PortProblems(int port)
    {
        if (port is not (0 or (>= 1024 and <= 65_535)))
        {
            yield return Text($"The port {port} cannot be used. Choose a port from 1024 to 65535.");
        }
        else if (RefusedByBrowsers.Contains(port))
        {
            yield return Text($"The port {port} cannot be used. Browsers refuse to open it. Choose another port, such as 5180.");
        }
    }

    private static IEnumerable<string> PeopleProblems(IReadOnlyList<TestPerson> people)
    {
        Dictionary<string, int> names = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < people.Count; i++)
        {
            if (people[i] is not { } person)
            {
                yield return Text($"Person {i + 1} is empty.");
                continue;
            }

            if (NameProblem(person.Name) is { } wrong)
            {
                yield return Text($"The name of person {i + 1} {wrong}.");
            }
            else if (!names.TryAdd(person.Name, i + 1))
            {
                yield return Text($"Person {i + 1} has the same name as person {names[person.Name]}.");
            }

            foreach (string role in person.Roles)
            {
                if (string.IsNullOrWhiteSpace(role))
                {
                    yield return Text($"Person {i + 1} has an empty role.");
                }
                else if (role is SiteAddress.Everybody or SiteAddress.SignedIn)
                {
                    yield return Text($"Person {i + 1} has the role \"{role}\", but this word has a fixed meaning.");
                }
                else if (NameProblem(role) is { } wrongRole)
                {
                    yield return Text($"A role of person {i + 1} {wrongRole}.");
                }
            }
        }
    }

    private static string? NameProblem(string name) => name switch
    {
        _ when string.IsNullOrWhiteSpace(name) => "is empty",
        _ when name.Length > LongestName => "is too long",
        _ when name.EnumerateRunes().Any(IsUnseen) || name.Trim().Length != name.Length => "has spaces at its ends or letters that cannot be seen",
        _ => null,
    };

    private static bool IsUnseen(System.Text.Rune letter) =>
        System.Text.Rune.GetUnicodeCategory(letter) is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator
        || letter.Value is 0x034F or 0x115F or 0x1160 or 0x2800 or 0x3164 or 0xFFA0 or (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF);

    private static IEnumerable<string> AddressProblems(Site site, Settings settings)
    {
        HashSet<string> roles = [.. site.People.Where(static person => person is not null).SelectMany(static person => person.Roles)];
        Dictionary<(string Method, string Path), int> seen = [];
        for (int i = 0; i < site.Addresses.Count; i++)
        {
            if (site.Addresses[i] is not { } address)
            {
                yield return Text($"Address {i + 1} is empty.");
                continue;
            }

            string name = Text($"Address {i + 1} ({Shown(address.Name)})");
            if (!seen.TryAdd((address.Method, address.Path), i + 1))
            {
                yield return Text($"{name} is the same as address {seen[(address.Method, address.Path)]}.");
            }

            foreach (string problem in SpellingProblems(address).Concat(AccessProblems(address, roles)).Concat(DataProblems(address, settings)))
            {
                yield return $"{name} {problem}";
            }
        }
    }

    private static IEnumerable<string> SpellingProblems(SiteAddress address)
    {
        if (!AddressBook.Methods.Contains(address.Method, StringComparer.Ordinal))
        {
            yield return address.Method == "HEAD"
                ? "must not name HEAD: it is answered through GET."
                : "has an unknown method. Allowed are GET, POST, PUT, PATCH and DELETE.";
        }

        if (address.Path == Vitals.HealthPath)
        {
            yield return "belongs to the web library, which answers there whether the website works. Choose another path.";
        }

        if (!AddressPath.IsLiteral(address.Path) && !HasPathKey(address))
        {
            yield return "has a wrong path. A path starts with \"/\", has only small letters, digits, \"-\", \"_\" and \"/\", no empty part and no \"/\" at the end. A GET path may end with a record number such as /{id}. In Agni text write /\\{id\\}.";
        }
    }

    internal static bool HasPathKey(SiteAddress address) =>
        address.Takes is [{ Kind: Field.NumberKind, Personal: false } key]
        && AddressPath.IsNumber(address.Method, address.Path, address.MostBytes, key.Name);

    private static IEnumerable<string> AccessProblems(SiteAddress address, HashSet<string> roles)
    {
        if (string.IsNullOrWhiteSpace(address.Access))
        {
            yield return "does not say who may use it.";
        }
        else if (address.Access is not (SiteAddress.Everybody or SiteAddress.SignedIn) && !roles.Contains(address.Access))
        {
            yield return $"asks for the role \"{Shown(address.Access)}\", but no person has this role.";
        }
    }

    private static IEnumerable<string> DataProblems(SiteAddress address, Settings settings)
    {
        if (address.MostBytes < 0)
        {
            yield return "has a size limit below zero.";
        }
        else if (address.MostBytes > settings.BodyBytes)
        {
            yield return Text($"has a size limit above {settings.BodyBytes} bytes, the most that the settings allow.");
        }

        if (address.Method == "GET" && address.Takes.Count > 0)
        {
            if (!HasPathKey(address))
            {
                yield return "takes body data, but GET takes none. For a record number, end the path with /{field}, declare one non-personal number field of that name and set the body limit to 0.";
            }
        }
        else if (address.MostBytes == 0 && address.Takes.Count > 0)
        {
            yield return "takes data, but its size limit is 0.";
        }
        else if (address.MostBytes >= 0 && Smallest(address.Takes) is var smallest && address.Takes.Count > 0 && address.MostBytes < smallest)
        {
            yield return Text($"takes data, but its size limit is too small. The smallest right data has {smallest} bytes.");
        }

        if (address.Gives.Count > 0 && Smallest(address.Gives) > settings.AnswerBytes)
        {
            yield return "gives data whose smallest size is above the most that an answer may have.";
        }

        foreach (string problem in FieldProblems("takes", address.Takes).Concat(FieldProblems("gives", address.Gives)))
        {
            yield return problem;
        }
    }

    private static long Smallest(IReadOnlyList<Field> fields) => 1 + fields.Sum(static field => field is null ? 0L : 4L + System.Text.Encoding.UTF8.GetByteCount(field.Name) + field.Kind switch
    {
        Field.TextKind => 2 + Math.Clamp(field.Least, 0, int.MaxValue),
        Field.YesNoKind => 4,
        _ => 1,
    });

    private static IEnumerable<string> FieldProblems(string direction, IReadOnlyList<Field> fields)
    {
        HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < fields.Count; i++)
        {
            string start = Text($"{direction} field {i + 1}");
            if (fields[i] is not { } field)
            {
                yield return $"{start}, which is empty.";
                continue;
            }

            if (!IsFieldName(field.Name))
            {
                yield return $"{start} with a wrong name. A name starts with a letter and has only letters, digits, \"-\" and \"_\", at most 100.";
            }
            else if (!names.Add(field.Name))
            {
                yield return $"{start}, but the name \"{field.Name}\" is already used.";
            }

            if (!Kinds.Contains(field.Kind, StringComparer.Ordinal))
            {
                yield return $"{start} of an unknown kind. Allowed are text, number and yes-no.";
            }

            if (field.Least > field.Most)
            {
                yield return $"{start}, whose least is above its most.";
            }

            if (field.Kind == Field.TextKind && field.Least < 0)
            {
                yield return $"{start}, a text with a length below zero.";
            }
        }
    }

    internal static bool IsFieldName(string name) =>
        !string.IsNullOrEmpty(name) && name.Length <= LongestName && char.IsAsciiLetter(name[0]) && name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '-' or '_');

    private static string Shown(string text) =>
        string.Concat(text.Take(LongestName).Select(static letter => letter is >= ' ' and <= '~' ? letter : '?'));

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
