using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private static readonly Dictionary<FunctionSymbol, CoreOperation> TextFunctionOperations = new(ReferenceEqualityComparer.Instance)
    {
        [TextFunctions.Find] = CoreOperation.TextFind,
        [TextFunctions.Split] = CoreOperation.TextSplit,
        [TextFunctions.Lines] = CoreOperation.TextLines,
        [TextFunctions.Trim] = CoreOperation.TextTrim,
        [TextFunctions.Replace] = CoreOperation.TextReplace,
        [TextFunctions.ToUpper] = CoreOperation.TextToUpper,
        [TextFunctions.ToLower] = CoreOperation.TextToLower,
        [TextFunctions.ToInt] = CoreOperation.TextToInt,
        [TextFunctions.ToFloat] = CoreOperation.TextToFloat,
    };

    private CorePrimitive LowerTextFunction(SyntaxNode call, FunctionSymbol function, List<CoreExpression> values, TextSpan at)
    {
        CoreExpression[] operands = TextFunctions.LooksForText(function)
            ? [.. values, new CoreConstant(CoreType.Text, Formatter.OneLine(_file.Tree, call), at)]
            : [.. values];
        return new CorePrimitive(TextFunctionOperations[function], operands, Names.TypeOf(function.ReturnType), at);
    }
}
