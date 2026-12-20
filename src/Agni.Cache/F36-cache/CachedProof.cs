using System.Globalization;

namespace Agni.Cache;

public sealed record CachedProof(string Certificate, long Work)
{
    private const string Header = "agni-proof 1\n";

    public string Encode()
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Work);
        return Header + Work.ToString(CultureInfo.InvariantCulture) + "\n" + Certificate;
    }

    public static CachedProof? Decode(string? text)
    {
        if (text is null || !text.StartsWith(Header, StringComparison.Ordinal))
        {
            return null;
        }

        int end = text.IndexOf('\n', Header.Length);
        if (end < 0)
        {
            return null;
        }

        ReadOnlySpan<char> number = text.AsSpan(Header.Length, end - Header.Length);
        if (number.Length is 0 or > 19 || (number[0] == '0' && number.Length > 1)
            || !long.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out long work))
        {
            return null;
        }

        return new CachedProof(text[(end + 1)..], work);
    }
}
