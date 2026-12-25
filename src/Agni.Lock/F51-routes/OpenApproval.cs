namespace Agni.Lock;

public sealed record OpenApproval(OpenKind Kind, string Program, string Subject, string Function, string ApprovedBy)
{
    public bool Covers(OpenItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Kind == item.Kind
            && string.Equals(Program, item.Program, StringComparison.Ordinal)
            && string.Equals(Subject, item.Subject, StringComparison.Ordinal)
            && string.Equals(Function, item.Function, StringComparison.Ordinal);
    }

    public bool SameAs(OpenApproval other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Kind == other.Kind
            && string.Equals(Program, other.Program, StringComparison.Ordinal)
            && string.Equals(Subject, other.Subject, StringComparison.Ordinal)
            && string.Equals(Function, other.Function, StringComparison.Ordinal);
    }
}
