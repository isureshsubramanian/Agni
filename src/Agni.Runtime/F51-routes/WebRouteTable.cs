using System.Globalization;
using System.Text;

namespace Agni.Runtime;

public sealed class WebRouteTable
{
    public const string FirstLine = "agni-routes 1";

    private const char FieldMark = '\t';

    private const char ItemMark = ',';

    private const char PartMark = ':';

    private const char CaseMark = '+';

    private const int FieldCount = 11;

    public WebRouteTable(IReadOnlyList<WebRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        for (int i = 0; i < routes.Count; i++)
        {
            if (routes[i] is null || routes[i].Number != i)
            {
                throw new ArgumentException("Route " + i.ToString(CultureInfo.InvariantCulture) + " must have the number " + i.ToString(CultureInfo.InvariantCulture) + ".", nameof(routes));
            }

            if (WebRouteProblem.Of(routes[i]) is { } problem)
            {
                throw new ArgumentException("Route " + i.ToString(CultureInfo.InvariantCulture) + " cannot be used: " + problem + ".", nameof(routes));
            }
        }

        Routes = [.. routes];
    }

    public IReadOnlyList<WebRoute> Routes { get; }

    public string Write()
    {
        var text = new StringBuilder(FirstLine).Append('\n');
        foreach (WebRoute route in Routes)
        {
            string[] fields =
            [
                Number(route.Number),
                Atom(route.Method),
                List(route.Pieces.Select(static piece => Parts(piece.IsValue ? "v" : "f", Atom(piece.Text)))),
                List(route.Inputs.Select(static input => Parts(Atom(input.Name), input.Source.ToString(), Atom(input.Key), input.Kind.ToString(), Atom(input.TypeName),
                    input.IsOptional ? "1" : "0", string.Join(CaseMark, input.Cases.Select(Atom))))),
                List(route.Access.Select(static access => Parts(access.Kind.ToString(), Atom(access.Choice), Atom(access.Case)))),
                List(Needs(route)),
                Parts(Number(route.Limits.BodyBytes), Number(route.Limits.Seconds), Number(route.Limits.Rows), Number(route.Limits.PerMinute)),
                Atom(route.Function),
                Atom(route.Place.File),
                Number(route.Place.Line),
                Number(route.Place.Column),
            ];
            text.Append(string.Join(FieldMark, fields)).Append('\n');
        }

        return text.ToString();
    }

    public static WebRouteTable Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] lines = text.Split('\n');
        if (lines.Length < 2 || !string.Equals(lines[0], FirstLine, StringComparison.Ordinal) || lines[^1].Length != 0)
        {
            throw new FormatException("This is not a route table written by this version of Agni.");
        }

        var routes = new List<WebRoute>();
        for (int i = 1; i < lines.Length - 1; i++)
        {
            WebRoute route = ReadRoute(lines[i]);
            if (route.Number != i - 1)
            {
                throw new FormatException("The route on line " + (i + 1).ToString(CultureInfo.InvariantCulture) + " must have the number " + (i - 1).ToString(CultureInfo.InvariantCulture) + ".");
            }

            if (WebRouteProblem.Of(route) is { } problem)
            {
                throw new FormatException("The route on line " + (i + 1).ToString(CultureInfo.InvariantCulture) + " cannot be used: " + problem + ".");
            }

            routes.Add(route);
        }

        return new WebRouteTable(routes);
    }

    private static WebRoute ReadRoute(string line)
    {
        string[] fields = line.Split(FieldMark);
        if (fields.Length != FieldCount)
        {
            throw new FormatException("A line of the route table has " + fields.Length.ToString(CultureInfo.InvariantCulture) + " fields instead of " + FieldCount.ToString(CultureInfo.InvariantCulture) + ".");
        }

        string[] limits = SplitParts(fields[6], 4);
        string[] needs = [.. Items(fields[5]).Select(Text)];
        if (needs.Any(static need => need is not ("fresh" or "device")) || needs.Distinct(StringComparer.Ordinal).Count() != needs.Length)
        {
            throw new FormatException("A route needs only fresh and device, each once.");
        }

        return new WebRoute(
            ReadSmallNumber(fields[0]),
            Text(fields[1]),
            [.. Items(fields[2]).Select(ReadPiece)],
            [.. Items(fields[3]).Select(ReadInput)],
            [.. Items(fields[4]).Select(ReadAccess)],
            needs.Contains("fresh", StringComparer.Ordinal),
            needs.Contains("device", StringComparer.Ordinal),
            new WebLimits(ReadNumber(limits[0]), ReadNumber(limits[1]), ReadNumber(limits[2]), ReadNumber(limits[3])),
            Text(fields[7]),
            new SourceLocation(Text(fields[8]), ReadSmallNumber(fields[9]), ReadSmallNumber(fields[10])));
    }

    private static WebPiece ReadPiece(string item)
    {
        string[] parts = SplitParts(item, 2);
        return parts[0] switch
        {
            "f" => new WebPiece(Text(parts[1]), IsValue: false),
            "v" => new WebPiece(Text(parts[1]), IsValue: true),
            _ => throw new FormatException("A piece of an address is 'f' or 'v'."),
        };
    }

    private static WebInput ReadInput(string item)
    {
        string[] parts = SplitParts(item, 7);
        return new WebInput(
            Text(parts[0]),
            Choice<WebInputSource>(parts[1]),
            Text(parts[2]),
            Choice<WebValueKind>(parts[3]),
            Text(parts[4]),
            parts[5] switch
            {
                "1" => true,
                "0" => false,
                _ => throw new FormatException("An input is optional with 1 and required with 0."),
            },
            parts[6].Length == 0 ? [] : [.. parts[6].Split(CaseMark).Select(Text)]);
    }

    private static WebAccess ReadAccess(string item)
    {
        string[] parts = SplitParts(item, 3);
        return new WebAccess(Choice<WebAccessKind>(parts[0]), Text(parts[1]), Text(parts[2]));
    }

    private static T Choice<T>(string atom) where T : struct, Enum
    {
        string text = Text(atom);
        foreach (T value in Enum.GetValues<T>())
        {
            if (string.Equals(value.ToString(), text, StringComparison.Ordinal))
            {
                return value;
            }
        }

        throw new FormatException("'" + text + "' is not a " + typeof(T).Name + ".");
    }

    private static string[] Items(string field) => field.Length == 0 ? [] : field.Split(ItemMark);

    private static List<string> Needs(WebRoute route)
    {
        var needs = new List<string>();
        if (route.NeedsFresh)
        {
            needs.Add("fresh");
        }

        if (route.NeedsDevice)
        {
            needs.Add("device");
        }

        return needs;
    }

    private static string[] SplitParts(string item, int count)
    {
        string[] parts = item.Split(PartMark);
        return parts.Length == count ? parts : throw new FormatException("An item of the route table has " + parts.Length.ToString(CultureInfo.InvariantCulture) + " parts instead of " + count.ToString(CultureInfo.InvariantCulture) + ".");
    }

    private static long ReadNumber(string atom)
    {
        if (atom.Length == 0 || atom.Length > 18 || (atom.Length > 1 && atom[0] == '0') || !atom.All(char.IsAsciiDigit))
        {
            throw new FormatException("'" + atom + "' is not a number of the route table.");
        }

        return long.Parse(atom, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    private static int ReadSmallNumber(string atom) => ReadNumber(atom) is var number && number <= int.MaxValue
        ? (int)number
        : throw new FormatException("'" + atom + "' is too large for the route table.");

    private static string Text(string atom)
    {
        string text = Uri.UnescapeDataString(atom);
        return string.Equals(Atom(text), atom, StringComparison.Ordinal)
            ? text
            : throw new FormatException("'" + atom + "' is not written the way the route table writes it.");
    }

    private static string Atom(string text) => Uri.EscapeDataString(text);

    private static string Number(long value) => value >= 0
        ? value.ToString(CultureInfo.InvariantCulture)
        : throw new ArgumentOutOfRangeException(nameof(value), value, "Numbers of the route table are never below zero.");

    private static string Parts(params string[] atoms) => string.Join(PartMark, atoms);

    private static string List(IEnumerable<string> items) => string.Join(ItemMark, items);
}
