namespace Agni.Runtime;

public sealed class WebCaller
{
    private WebCaller(long? owner, IReadOnlyList<string> roles, string? key)
    {
        Owner = owner;
        Roles = roles;
        Key = key;
    }

    public static WebCaller Nobody { get; } = new(null, [], null);

    public long? Owner { get; }

    public bool SignedIn => Owner is not null;

    public IReadOnlyList<string> Roles { get; }

    public string? Key { get; }

    public static WebCaller Person(long owner, IReadOnlyList<string> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);
        return new WebCaller(owner, [.. roles], null);
    }

    public static WebCaller Program(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new WebCaller(null, [], key);
    }
}
