using System.Text;

namespace Agni.Runtime;

public sealed class JsonFields
{
    public const char Separator = '\uFFFF';

    public const char Needed = '!';

    public const char Optional = '?';

    public const char Kind = '=';

    private readonly byte[][] _written;
    private readonly bool[] _optional;
    private string? _oneOf;

    internal JsonFields(string described)
    {
        string[] parts = described.Length == 0 ? [] : described.Split(Separator);
        HasKind = parts is [{ Length: 1 } first, ..] && first[0] == Kind;
        string[] fields = HasKind ? parts[1..] : parts;
        Names = [.. fields.Select(static f => f[1..])];
        _optional = [.. fields.Select(static f => f[0] == Optional)];
        _written = [.. Names.Select(Encoding.UTF8.GetBytes)];
    }

    public IReadOnlyList<string> Names { get; }

    internal bool HasKind { get; }

    internal string OneOf => _oneOf ??= JsonMessages.OneOf(Names);

    internal bool IsOptional(int field) => _optional[field];

    internal int Find(ReadOnlySpan<byte> name, int likely)
    {
        if (likely < _written.Length && name.SequenceEqual(_written[likely]))
        {
            return likely;
        }

        for (int i = 0; i < _written.Length; i++)
        {
            if (name.SequenceEqual(_written[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
