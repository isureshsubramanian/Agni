namespace Agni.Runtime;

public static class DatabaseLists
{
    public static long[] Ints(AgniList<long> list) => Copy(list);

    public static string[] Texts(AgniList<string> list) => Copy(list);

    private static T[] Copy<T>(AgniList<T> list)
    {
        ArgumentNullException.ThrowIfNull(list);
        var items = new T[checked((int)list.Length)];
        for (int i = 0; i < items.Length; i++)
        {
            items[i] = list.ItemAt(i);
        }

        return items;
    }
}
