using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace Agni.Runtime;

public static partial class AgniText
{
    private const int LongestShown = 60;

    private const NumberStyles DecimalStyle = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent;

    public static string Trim(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Trim();
    }

    public static string ToUpper(string text) => ChangeCase(text, static point => LetterCases.ToUpper(point));

    public static string ToLower(string text) => ChangeCase(text, static point => LetterCases.ToLower(point));

    public static long PlaceOf(string text, string part)
    {
        ArgumentNullException.ThrowIfNull(text);
        int at = text.IndexOf(part, StringComparison.Ordinal);
        return at <= 0 ? at : Length(text[..at]);
    }

    public static AgniOption<long> Find(string text, string part)
    {
        long place = PlaceOf(text, part);
        return place < 0 ? new AgniNone<long>() : new AgniSome<long>(place);
    }

    public static IReadOnlyList<string> Pieces(string text, string separator)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Split(separator, StringSplitOptions.None);
    }

    public static AgniList<string> Split(string text, string separator, string where, SourceLocation location)
    {
        StopWhenEmpty(separator, where, location);
        return ListOf(Pieces(text, separator));
    }

    public static IReadOnlyList<string> LinesOf(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var lines = new List<string>();
        int start = 0;
        while (start < text.Length)
        {
            int end = text.IndexOf('\n', start);
            if (end < 0)
            {
                lines.Add(text[start..]);
                break;
            }

            lines.Add(text[start..(end > start && text[end - 1] == '\r' ? end - 1 : end)]);
            start = end + 1;
        }

        return lines;
    }

    public static AgniList<string> Lines(string text) => ListOf(LinesOf(text));

    public static long ReplacedLength(string text, string part, string replacement)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentException.ThrowIfNullOrEmpty(part);
        ArgumentNullException.ThrowIfNull(replacement);
        long growth = (long)replacement.Length - part.Length;
        if (growth <= 0)
        {
            return text.Length;
        }

        long found = 0;
        int at = text.IndexOf(part, StringComparison.Ordinal);
        while (at >= 0)
        {
            found++;
            at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal);
        }

        return text.Length + (found * growth);
    }

    public static string Replace(string text, string part, string replacement, string where, SourceLocation location) =>
        Replace(text, part, replacement, where, location, location);

    public static string Replace(string text, string part, string replacement, string where, SourceLocation location, SourceLocation sizeLocation) =>
        ReplaceAt(text, part, replacement, where, location, SizeLimit.LegacyLocation(sizeLocation));

    public static string ReplaceAt(string text, string part, string replacement, string where, SourceLocation location, SourceLocation sizeLocation)
    {
        StopWhenEmpty(part, where, location);
        StopWhenTooLong(ReplacedLength(text, part, replacement), sizeLocation);
        return text.Replace(part, replacement, StringComparison.Ordinal);
    }

    public static string Join(AgniList<string> parts, string separator) => Join(parts, separator, default);

    public static string Join(AgniList<string> parts, string separator, SourceLocation location) =>
        JoinAt(parts, separator, SizeLimit.LegacyLocation(location));

    public static string JoinAt(AgniList<string> parts, string separator, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(parts);
        ArgumentNullException.ThrowIfNull(separator);
        int count = (int)parts.Length;
        var pieces = new string[count];
        for (int i = 0; i < count; i++)
        {
            pieces[i] = parts.ItemAt(i);
        }

        StopWhenTooLong(JoinedLength(pieces, separator), location);
        return string.Join(separator, pieces);
    }

    public static long JoinedLength(IReadOnlyCollection<string> pieces, string separator)
    {
        ArgumentNullException.ThrowIfNull(pieces);
        ArgumentNullException.ThrowIfNull(separator);
        return pieces.Sum(static piece => (long)piece.Length) + (separator.Length * Math.Max(0L, pieces.Count - 1L));
    }

    public static bool TryToInt(string text, out long value, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(text);
        value = 0;
        ReadOnlySpan<char> digits = WithoutSign(text);
        if (digits.IsEmpty || digits.ContainsAnyExceptInRange('0', '9'))
        {
            problem = Quoted(text) + " is not a whole number";
            return false;
        }

        problem = long.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value)
            ? null
            : Quoted(text) + " does not fit in an Int";
        return problem is null;
    }

    public static AgniResult<long, string> ToInt(string text) =>
        TryToInt(text, out long value, out string? problem) ? new AgniOk<long, string>(value) : new AgniErr<long, string>(problem);

    public static bool TryToFloat(string text, out double value, [NotNullWhen(false)] out string? problem)
    {
        ArgumentNullException.ThrowIfNull(text);
        value = 0;
        if (!IsDecimal(WithoutSign(text)) || !double.TryParse(text, DecimalStyle, CultureInfo.InvariantCulture, out value))
        {
            problem = Quoted(text) + " is not a decimal number";
            return false;
        }

        problem = double.IsFinite(value) ? null : Quoted(text) + " does not fit in a Float";
        return problem is null;
    }

    public static AgniResult<double, string> ToFloat(string text) =>
        TryToFloat(text, out double value, out string? problem) ? new AgniOk<double, string>(value) : new AgniErr<double, string>(problem);

    private static string ChangeCase(string text, Func<int, int> change)
    {
        ArgumentNullException.ThrowIfNull(text);
        var changed = new StringBuilder(text.Length);
        foreach (Rune rune in text.EnumerateRunes())
        {
            int point = change(rune.Value);
            if (point <= char.MaxValue)
            {
                changed.Append((char)point);
            }
            else
            {
                changed.Append(new Rune(point));
            }
        }

        return changed.ToString();
    }

    private static AgniList<string> ListOf(IReadOnlyList<string> pieces)
    {
        var list = new AgniList<string>(pieces.Count);
        foreach (string piece in pieces)
        {
            list.Add(piece);
        }

        return list;
    }

    private static ReadOnlySpan<char> WithoutSign(string text) =>
        text.Length > 0 && text[0] is '+' or '-' ? text.AsSpan(1) : text;

    private static bool IsDecimal(ReadOnlySpan<char> text)
    {
        int whole = LeadingDigits(text);
        text = text[whole..];
        int fraction = 0;
        if (!text.IsEmpty && text[0] == '.')
        {
            fraction = LeadingDigits(text[1..]);
            text = text[(1 + fraction)..];
        }

        if (whole + fraction == 0 || text.IsEmpty)
        {
            return whole + fraction > 0;
        }

        if (text[0] is not ('e' or 'E'))
        {
            return false;
        }

        text = text[1..];
        if (!text.IsEmpty && text[0] is '+' or '-')
        {
            text = text[1..];
        }

        return !text.IsEmpty && LeadingDigits(text) == text.Length;
    }

    private static int LeadingDigits(ReadOnlySpan<char> text)
    {
        int end = text.IndexOfAnyExceptInRange('0', '9');
        return end < 0 ? text.Length : end;
    }

    private static string Quoted(string text) =>
        "'" + (TryPart(text, 0, LongestShown) is { } start && start.Length < text.Length ? start + "..." : text) + "'";

    private static void StopWhenEmpty(string part, string where, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(part);
        if (part.Length == 0)
        {
            FailEmpty(where, location);
        }
    }

    private static void StopWhenTooLong(long length, SourceLocation location)
    {
        if (length > SizeLimit.LargestText)
        {
            SizeLimit.TooLarge("text", "UTF-16 code units", SizeLimit.LargestText, location);
        }
    }

    [DoesNotReturn]
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void FailEmpty(string where, SourceLocation location) =>
        ProgramStop.Stop(StopKind.EmptyTextToFind, location, where);
}
