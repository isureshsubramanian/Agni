namespace Agni.Cache;

public interface ICertificateStore
{
    string? Read(CacheKey key);

    void Write(CacheKey key, string certificate);
}
