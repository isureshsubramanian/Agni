namespace Agni.Web;

public sealed class ProgramKey(string owner, IReadOnlyList<string> rights, DateTimeOffset ends)
{
    private volatile bool _cancelled;

    public string Owner { get; } = owner;

    public IReadOnlyList<string> Rights { get; } = rights;

    public DateTimeOffset Ends { get; } = ends;

    public string? Number { get; init; }

    public long? OwnerNumber { get; init; }

    public string? Changer => OwnerNumber is { } owner && Number is { } number
        ? string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{owner} key {number}")
        : null;

    public bool Cancelled
    {
        get => _cancelled;
        set => _cancelled = value;
    }
}
