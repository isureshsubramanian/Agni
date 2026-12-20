namespace Agni.LibraryReaderFixture;

public static class DelegateFixture
{
    public delegate string Rewrite(string text);

    public static long Apply(Func<long, long> callback, long value) => callback(value);

    public static int Compare(Comparison<long> callback) => callback(9, 4);

    public static string Repair(Rewrite callback) => callback(new string((char)0xd800, 1));

    public static string GiveAbsent(Rewrite callback) => callback(null!);
}
