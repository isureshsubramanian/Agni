using Agni.Semantics;

namespace Agni.Core;

public sealed record LabelPath(FunctionLabels Label, IReadOnlyList<string> Functions, string Cause)
{
    public string Route =>
        Functions.Count == 1
            ? Cause.Length == 0 ? string.Empty : ": it " + Cause
            : " through " + string.Join(", then ", Functions.Skip(1)) + (Cause.Length == 0 ? string.Empty : ", which " + Cause);

    public string Reading => Functions[0] + " " + FunctionLabelNames.Does(Label) + Route;
}
