namespace Agni.Web.Access;

public interface IAccessTransaction
{
    T? Read<T>(string key) where T : class;

    void Write<T>(string key, T value, DateTimeOffset? expires = null) where T : class;

    void Remove<T>(string key) where T : class;

    CancellationToken WatchRemoval<T>(string key) where T : class;
}
