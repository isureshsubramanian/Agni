using System.Globalization;
using System.Text;

namespace Agni.Runtime;

public sealed class WebStaticTable(IReadOnlyList<WebStaticLine> lines)
{
    public const string FirstLine = "agni-files 1";

    public const string FolderEnd = ".files";

    private const char FieldMark = '\t';

    private const char ItemMark = ',';

    private const char PartMark = ':';

    public IReadOnlyList<WebStaticLine> Lines { get; } = [.. lines ?? throw new ArgumentNullException(nameof(lines))];

    public string Write()
    {
        var text = new StringBuilder(FirstLine).Append('\n');
        foreach (WebStaticLine line in Lines)
        {
            string access = string.Join(ItemMark, line.Access.Select(static a => string.Join(PartMark, a.Kind.ToString(), Atom(a.Choice), Atom(a.Case))));
            text.Append(string.Join(FieldMark, "line", Atom(line.Address), Atom(line.Folder), access, Atom(line.Place.File), Number(line.Place.Line), Number(line.Place.Column))).Append('\n');
            foreach (WebStaticFile file in line.Files)
            {
                text.Append(string.Join(FieldMark, "file", Atom(file.Address), Atom(file.RelativePath), Number(file.Length), Atom(file.ContentType), Atom(file.Hash), Atom(file.Parts))).Append('\n');
            }
        }

        return text.ToString();
    }

    public static WebStaticTable Read(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        string[] rows = text.Split('\n');
        if (rows.Length < 2 || !string.Equals(rows[0], FirstLine, StringComparison.Ordinal) || rows[^1].Length != 0)
        {
            throw new FormatException("This is not a table of static files written by this version of Agni.");
        }

        var lines = new List<WebStaticLine>();
        List<WebStaticFile>? files = null;
        for (int i = 1; i < rows.Length - 1; i++)
        {
            string[] fields = rows[i].Split(FieldMark);
            switch (fields[0])
            {
                case "line" when fields.Length == 7:
                    files = [];
                    lines.Add(new WebStaticLine(
                        Text(fields[1]),
                        Text(fields[2]),
                        [.. Items(fields[3]).Select(ReadAccess)],
                        files,
                        new SourceLocation(Text(fields[4]), SmallNumber(fields[5]), SmallNumber(fields[6]))));
                    break;
                case "file" when fields.Length == 7 && files is not null:
                    files.Add(new WebStaticFile(Text(fields[1]), Text(fields[2]), ReadNumber(fields[3]), Text(fields[4]), Text(fields[5]), Text(fields[6])));
                    break;
                default:
                    throw new FormatException("Line " + (i + 1).ToString(CultureInfo.InvariantCulture) + " of the table of static files is not a line or a file.");
            }
        }

        return new WebStaticTable(lines);
    }

    private static WebAccess ReadAccess(string item)
    {
        string[] parts = item.Split(PartMark);
        if (parts.Length != 3 || !Enum.TryParse(parts[0], ignoreCase: false, out WebAccessKind kind) || !Enum.IsDefined(kind) || !string.Equals(kind.ToString(), parts[0], StringComparison.Ordinal))
        {
            throw new FormatException("An access item of the table of static files is not written the way Agni writes it.");
        }

        return new WebAccess(kind, Text(parts[1]), Text(parts[2]));
    }

    private static string[] Items(string field) => field.Length == 0 ? [] : field.Split(ItemMark);

    private static long ReadNumber(string atom) =>
        atom.Length is > 0 and <= 18 && (atom.Length == 1 || atom[0] != '0') && atom.All(char.IsAsciiDigit)
            ? long.Parse(atom, NumberStyles.None, CultureInfo.InvariantCulture)
            : throw new FormatException("'" + atom + "' is not a number of the table of static files.");

    private static int SmallNumber(string atom) => ReadNumber(atom) is var number && number <= int.MaxValue
        ? (int)number
        : throw new FormatException("'" + atom + "' is too large for the table of static files.");

    private static string Text(string atom)
    {
        string text = Uri.UnescapeDataString(atom);
        return string.Equals(Atom(text), atom, StringComparison.Ordinal)
            ? text
            : throw new FormatException("'" + atom + "' is not written the way the table of static files writes it.");
    }

    private static string Atom(string text) => Uri.EscapeDataString(text);

    private static string Number(long value) => value >= 0
        ? value.ToString(CultureInfo.InvariantCulture)
        : throw new ArgumentOutOfRangeException(nameof(value), value, "Numbers of the table of static files are never below zero.");
}
