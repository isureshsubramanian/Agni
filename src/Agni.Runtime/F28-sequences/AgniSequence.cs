using System.Collections;

namespace Agni.Runtime;

public abstract class AgniSequence<T> : IEnumerable<T>, ISequence
{
    public IEnumerator<T> GetEnumerator() => Restart().CreateEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    protected abstract AgniSequence<T> Restart();

    protected abstract IEnumerator<T> CreateEnumerator();

    public AgniList<T> ToList()
    {
        var list = new AgniList<T>(0);
        foreach (T item in this)
        {
            list.Add(item);
        }

        return list;
    }
}
