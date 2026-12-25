using Agni.Core;
using Agni.Semantics;

namespace Agni.SpecQuality;

public sealed record SheetLabels(IReadOnlyList<LabelPath> Paths)
{
    public FunctionLabels All => Paths.Aggregate(FunctionLabels.None, static (labels, path) => labels | path.Label);

    public IReadOnlyList<string> Reasons(FunctionLabels labels) =>
        [.. Paths.Where(path => labels.HasFlag(path.Label))
            .GroupBy(static path => (Function: path.Functions[0], path.Route))
            .Select(static same => same.Key.Function + " "
                + FunctionLabelNames.Does(same.Aggregate(FunctionLabels.None, static (all, path) => all | path.Label)) + same.Key.Route)];
}
