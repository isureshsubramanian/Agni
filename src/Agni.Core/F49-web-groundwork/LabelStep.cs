using Agni.Semantics;

namespace Agni.Core;

internal sealed class LabelStep
{
    public List<(FunctionLabels Labels, string Cause)> Touches { get; } = [];

    public HashSet<string> Next { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<string> InOrder { get; private set; } = [];

    public HashSet<string> Values { get; } = new(StringComparer.Ordinal);

    public bool CallsValue { get; set; }

    public bool ReadsSequence { get; set; }

    public bool Prints { get; set; }

    public LabelStep Complete()
    {
        InOrder = [.. Next.Order(StringComparer.Ordinal)];
        return this;
    }
}
