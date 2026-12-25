using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreCall LowerPageCut(SyntaxNode call, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        var access = new FieldAccessSyntax(syntax.Callee);
        SyntaxNode[] arguments = [.. syntax.Arguments.Select(static argument => argument.Value)];
        List<CoreExpression> values = Combine([LowerPart(access.Target), LowerPart(arguments[0]), LowerPart(arguments[1])], into);
        CoreType page = TypeOf(call);
        CoreType next = Names.TypeOf(BuiltInTypes.OptionOf(AgniType.IntType));
        string helper = PageCutHelper.Make(page, values[0].Type, values[1].Type, values[2].Type, next, _file.ModuleName, syntax.Callee.Span, _lifted.Functions);
        return new CoreCall(helper, values, page, call.Span);
    }
}
