namespace Agni.Core;

public sealed record CoreRangeShape(string? Range, IReadOnlyList<CoreRangeShape?> Arguments)
{
    public CoreRangeShape? Argument(int index) => index < Arguments.Count ? Arguments[index] : null;

    public bool Equals(CoreRangeShape? other) =>
        other is not null && string.Equals(Range, other.Range, StringComparison.Ordinal) && Arguments.SequenceEqual(other.Arguments);

    public override int GetHashCode() => HashCode.Combine(Range, Arguments.Count);
}
