using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreRead LowerOrErr(SyntaxNode call, CallSyntax syntax, List<CoreStatement> into)
    {
        SyntaxNode target = new FieldAccessSyntax(syntax.Callee).Target;
        SyntaxNode problem = syntax.Arguments.Single().Value;
        CoreRead option = Hold(LowerValue(target, into), target.Span, into);
        CoreRead failure = Hold(LowerValue(problem, into), problem.Span, into);
        TextSpan at = call.Span;
        CoreType type = TypeOf(call);
        CoreLocal result = Temporary(type, at);
        var present = new CoreGetField(option, BuiltInTypes.Some, 0, type.Arguments[0], at);
        into.Add(new CoreIf(new CoreIsCase(option, BuiltInTypes.Some, at),
            [Set(result, new CoreConstruct(type, BuiltInTypes.Ok, [present], at), at)],
            [Set(result, new CoreConstruct(type, BuiltInTypes.Err, [failure], at), at)],
            at));
        return new CoreRead(result, at);
    }

    private CoreConstruct LowerPassedFailure(SyntaxNode expression, CoreRead held, AgniType operand, CoreType target, TextSpan at)
    {
        CoreExpression failure = new CoreGetField(held, BuiltInTypes.Err, 0, Names.TypeOf(operand.Failure!), at);
        if (_file.SymbolOf(expression) is CaseSymbol conversion)
        {
            failure = new CoreConstruct(target.Arguments[1], conversion.Name, [failure], at);
        }

        return new CoreConstruct(target, BuiltInTypes.Err, [failure], at);
    }
}
