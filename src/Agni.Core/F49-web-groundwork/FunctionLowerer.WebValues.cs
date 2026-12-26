using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreChoose LowerWebValueConversion(SyntaxNode call, AgniType type, List<CoreStatement> into)
    {
        SyntaxNode argument = Expression(call.ChildNode(SyntaxKind.ArgumentList)!.ChildNodes().First(n => n.Kind == SyntaxKind.Argument));
        CoreExpression value = LowerValue(argument, into);
        CoreExpression kept = value is CoreConstant ? value : Hold(value, argument.Span, into);
        CoreType result = TypeOf(call);
        return new CoreChoose(
            WebValueLowering.Fits(kept, type, call.Span),
            new CoreConstruct(result, BuiltInTypes.Ok, [kept], call.Span),
            new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstant(CoreType.Text, "the text is not " + WebValueChecks.Wanted(type.Name), call.Span)], call.Span),
            call.Span);
    }

    private bool _makesTestSecret;

    private CoreExpression LowerWebValueCall(SyntaxNode call, FunctionSymbol function, List<CoreExpression> arguments)
    {
        if (ReferenceEquals(function, WebValueFunctions.Now))
        {
            return new CorePrimitive(CoreOperation.WebNow, [], CoreType.Text, call.Span);
        }

        if (ReferenceEquals(function, WebValueFunctions.SameSecret))
        {
            return new CorePrimitive(CoreOperation.SecretSame, arguments, CoreType.Bool, call.Span);
        }

        _makesTestSecret |= ReferenceEquals(function, WebValueFunctions.TestSecret);
        return arguments.Single();
    }

    private CorePrimitive? OrderedWebValues(BinarySyntax binary, CoreOperation comparison, List<CoreExpression> operands, TextSpan at)
    {
        if (comparison is CoreOperation.Equal or CoreOperation.NotEqual
            || !(WebValueTypes.IsOrdered(_file.TypeOf(binary.Left)) || WebValueTypes.IsOrdered(_file.TypeOf(binary.Right))))
        {
            return null;
        }

        var compared = new CorePrimitive(CoreOperation.CompareText, operands, CoreType.IntType, at);
        return new CorePrimitive(comparison, [compared, new CoreConstant(CoreType.IntType, 0L, at)], CoreType.Bool, at);
    }
}
