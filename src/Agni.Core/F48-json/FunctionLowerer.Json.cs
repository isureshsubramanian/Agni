using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreCall LowerJson(SyntaxNode call, JsonCall json, List<CoreStatement> into)
    {
        SyntaxNode[] written = [.. new[] { json.Value, json.Most, json.IgnoreUnknown }.OfType<SyntaxNode>().OrderBy(static n => n.Span.Start)];
        List<CoreExpression> values = Combine([.. written.Select(LowerPart)], into);
        CoreExpression? Given(SyntaxNode? node) => node is null ? null : values[Array.IndexOf(written, node)];
        CoreType result = TypeOf(call);
        if (!json.Reads)
        {
            return new CoreCall(_lifted.Json.To(json.Type), values, result, call.Span);
        }

        return new CoreCall(
            _lifted.Json.From(json.Type),
            [
                Given(json.Value)!,
                Given(json.Most) ?? new CoreConstant(CoreType.IntType, JsonTypes.UsualMost, call.Span),
                Given(json.IgnoreUnknown) ?? new CoreConstant(CoreType.Bool, false, call.Span),
            ],
            result,
            call.Span);
    }
}
