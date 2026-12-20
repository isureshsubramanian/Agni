using Agni.Core;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.SpecQuality;

public enum ProbeAnswer
{
    Holds,
    DoesNotHold,
    NotChecked,
}

public sealed record ProbeResult(
    ProbeAnswer Answer,
    IReadOnlyList<(string Name, string Value)> Inputs,
    string Reason);

public sealed record SpecFinding(
    string Id,
    string Function,
    string Kind,
    string Message,
    string? Suggestion,
    IReadOnlyList<(string Name, string Value)> Inputs);

public sealed record SpecSource(string Path, string Text)
{
    public Func<string, string, CancellationToken, Task<CheckedProgram>>? CheckProgram { get; init; }

    public Func<SyntaxTree, CancellationToken, Task<CheckedFile>>? Check { get; init; }

    public Func<CoreProgram, CoreProgram>? PrepareVerification { get; init; }
}

public sealed class SpecBudget
{
    public const long DefaultLimit = 200_000_000;

    private readonly Lock _gate = new();

    private int _nextProbe;

    private long _used;

    public SpecBudget(long limit = DefaultLimit)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(limit);
        Limit = limit;
    }

    public long Limit { get; }

    public long Used
    {
        get
        {
            lock (_gate)
            {
                return _used;
            }
        }
    }

    public long Remaining => Math.Max(0, Limit - Used);

    public bool IsExhausted => Used >= Limit;

    public void Spend(long workUnits)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(workUnits);
        lock (_gate)
        {
            _used = workUnits >= Limit - _used ? Limit : _used + workUnits;
        }
    }

    internal int NextProbeNumber() => Interlocked.Increment(ref _nextProbe);
}
