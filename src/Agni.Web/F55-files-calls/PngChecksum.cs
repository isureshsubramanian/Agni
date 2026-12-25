namespace Agni.Web;

internal static class PngChecksum
{
    private static readonly uint[] s_table = [.. Enumerable.Range(0, 256).Select(static value =>
    {
        uint rest = (uint)value;
        for (int bit = 0; bit < 8; bit++)
        {
            rest = (rest & 1) == 0 ? rest >> 1 : (rest >> 1) ^ 0xedb88320;
        }

        return rest;
    })];

    internal static uint Of(ReadOnlySpan<byte> kindAndPayload)
    {
        uint rest = uint.MaxValue;
        foreach (byte value in kindAndPayload)
        {
            rest = s_table[(byte)(rest ^ value)] ^ (rest >> 8);
        }

        return ~rest;
    }
}
