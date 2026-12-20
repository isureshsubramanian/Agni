namespace Agni.Core;

public sealed class CoreKeeperValue
{
    private readonly object?[] _fields;

    public CoreKeeperValue(string type, IReadOnlyList<object?> fields)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(type);
        ArgumentNullException.ThrowIfNull(fields);
        Type = type;
        _fields = [.. fields];
    }

    public string Type { get; }

    public IReadOnlyList<object?> Fields => _fields;

    internal object? Get(int field) => _fields[field];

    internal void Set(int field, object? value) => _fields[field] = value;

    public override string ToString() => Type;
}

internal sealed partial class CoreMachine
{
    private CoreKeeperValue[]? _openVisit;

    private object? ApplyKeeper(CorePrimitive primitive, object?[] a)
    {
        switch (primitive.Operation)
        {
            case CoreOperation.KeeperMake:
                return new CoreKeeperValue(primitive.Type.Name, a);
            case CoreOperation.KeeperGet:
                return Keeper(a[0]).Get(FieldIndex(a[1]));
            case CoreOperation.KeeperSet:
                Keeper(a[0]).Set(FieldIndex(a[1]), a[2]);
                return null;
            case CoreOperation.KeeperEnter:
                if (_openVisit is not null)
                {
                    throw new InvalidOperationException("The core form opened a visit to a keeper while another visit was still open.");
                }

                _openVisit = [.. a.Select(Keeper)];
                return null;
            case CoreOperation.KeeperLeave:
                CoreKeeperValue[] leaving = [.. a.Select(Keeper)];
                if (_openVisit is null || !_openVisit.SequenceEqual(leaving, ReferenceEqualityComparer.Instance))
                {
                    throw new InvalidOperationException("The core form left a visit to a keeper that was not the open visit.");
                }

                _openVisit = null;
                return null;
            default:
                throw new NotSupportedException($"The operation {primitive.Operation} is not a keeper operation.");
        }
    }

    private void NoVisitLeftOpen()
    {
        if (_openVisit is not null)
        {
            throw new InvalidOperationException("The core form finished a run with a visit to a keeper still open.");
        }
    }

    private static CoreKeeperValue Keeper(object? value) =>
        value as CoreKeeperValue ?? throw new InvalidOperationException("The core form expected a keeper.");

    private static int FieldIndex(object? value) =>
        value is long index ? checked((int)index) : throw new InvalidOperationException("The core form expected a keeper field number.");
}
