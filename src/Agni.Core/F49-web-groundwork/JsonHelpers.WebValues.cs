using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class JsonHelpers
{
    private sealed partial class Builder
    {
        private CoreExpression ReadWebValue(AgniType type, bool asText, CoreLocal input, List<CoreStatement> into)
        {
            CoreLocal before = Count(input, into);
            CoreExpression held = Read(AgniType.Text, asText, input, into);
            if (type.Kind == TypeKind.CheckedText)
            {
                into.Add(If(IsGood(input, before), [If(WebValueLowering.Fits(held, type, default), [], [Report(input, "must be " + WebValueChecks.Wanted(type.Name))])]));
            }

            return held;
        }
    }
}
