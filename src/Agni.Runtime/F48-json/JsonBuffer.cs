using System.Buffers;

namespace Agni.Runtime;

internal sealed class JsonBuffer
{
    private const int FirstSize = 256;

    private char[] _held = ArrayPool<char>.Shared.Rent(FirstSize);

    public int Length { get; private set; }

    public Span<char> Space(int most)
    {
        if (most > _held.Length - Length)
        {
            Grow(most);
        }

        return _held.AsSpan(Length);
    }

    public void Use(int length) => Length += length;

    public void Append(char one)
    {
        Space(1)[0] = one;
        Length++;
    }

    public void Append(ReadOnlySpan<char> more)
    {
        more.CopyTo(Space(more.Length));
        Length += more.Length;
    }

    public void Repeat(int start, int length)
    {
        Span<char> space = Space(length);
        _held.AsSpan(start, length).CopyTo(space);
        Length += length;
    }

    public string Take()
    {
        string made = new(_held, 0, Length);
        Clear();
        return made;
    }

    public void Clear()
    {
        GiveBack();
        _held = [];
        Length = 0;
    }

    private void Grow(int more)
    {
        long size = Math.Max((long)_held.Length * 2, (long)Length + more);
        char[] larger = ArrayPool<char>.Shared.Rent((int)Math.Min(size, Array.MaxLength));
        _held.AsSpan(0, Length).CopyTo(larger);
        GiveBack();
        _held = larger;
    }

    private void GiveBack()
    {
        if (_held.Length > 0)
        {
            _held.AsSpan(0, Length).Clear();
            ArrayPool<char>.Shared.Return(_held);
        }
    }
}
