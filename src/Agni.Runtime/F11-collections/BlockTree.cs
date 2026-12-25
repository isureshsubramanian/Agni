namespace Agni.Runtime;

internal readonly struct BlockTree<T>
{
    private const int Bits = 5;
    private const int Width = 1 << Bits;
    private const int Mask = Width - 1;
    private readonly object _root;
    private readonly int _shift;

    private BlockTree(object root, int shift)
    {
        _root = root;
        _shift = shift;
    }

    public T this[int index]
    {
        get
        {
            object block = _root;
            for (int shift = _shift; shift > 0; shift -= Bits)
            {
                block = ((object[])block)[(index >> shift) & Mask];
            }

            return ((T[])block)[index & Mask];
        }
    }

    public static BlockTree<T> Of(ReadOnlySpan<T> items)
    {
        var level = new object[Math.Max(1, (int)(((long)items.Length + Mask) >> Bits))];
        for (int i = 0; i < level.Length; i++)
        {
            var block = new T[Width];
            items[Math.Min(i << Bits, items.Length)..(int)Math.Min(((long)i + 1) << Bits, items.Length)].CopyTo(block);
            level[i] = block;
        }

        int shift = 0;
        while (level.Length > 1)
        {
            var above = new object[(level.Length + Mask) >> Bits];
            for (int i = 0; i < above.Length; i++)
            {
                var block = new object[Width];
                Array.Copy(level, i << Bits, block, 0, Math.Min(Width, level.Length - (i << Bits)));
                above[i] = block;
            }

            level = above;
            shift += Bits;
        }

        return new BlockTree<T>(level[0], shift);
    }

    public BlockTree<T> With(int index, T item)
    {
        if ((index >> _shift) < Width)
        {
            return new BlockTree<T>(Changed(_root, _shift, index, item), _shift);
        }

        var root = new object[Width];
        root[0] = _root;
        return new BlockTree<T>(Changed(root, _shift + Bits, index, item), _shift + Bits);
    }

    public void CopyTo(int start, Span<T> target)
    {
        int done = 0;
        while (done < target.Length)
        {
            int index = start + done;
            object block = _root;
            for (int shift = _shift; shift > 0; shift -= Bits)
            {
                block = ((object[])block)[(index >> shift) & Mask];
            }

            int length = Math.Min(Width - (index & Mask), target.Length - done);
            ((T[])block).AsSpan(index & Mask, length).CopyTo(target[done..]);
            done += length;
        }
    }

    private static object Changed(object? block, int shift, int index, T item)
    {
        if (shift == 0)
        {
            var items = new T[Width];
            ((T[]?)block)?.CopyTo(items, 0);
            items[index & Mask] = item;
            return items;
        }

        var blocks = new object[Width];
        ((object[]?)block)?.CopyTo(blocks, 0);
        ref object below = ref blocks[(index >> shift) & Mask];
        below = Changed(below, shift - Bits, index, item);
        return blocks;
    }
}
