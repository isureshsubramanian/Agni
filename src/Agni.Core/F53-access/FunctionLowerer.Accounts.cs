using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CorePrimitive LowerUserHas(SyntaxNode call, CallSyntax syntax, List<CoreStatement> into)
    {
        SyntaxNode target = new FieldAccessSyntax(syntax.Callee).Target;
        SyntaxNode written = syntax.Arguments.Single().Value;
        CaseSymbol role = _file.SymbolOf(written) as CaseSymbol ?? throw Unexpected(written, "names no role");
        CoreExpression user = LowerValue(target, into);
        CoreType roles = Names.TypeOf(CollectionTypes.SetOf(AgniType.Text));
        var held = new CoreGetField(user, AccountTypes.UserName, AccountTypes.RolesIndex, roles, target.Span);
        return new CorePrimitive(CoreOperation.SetContains, [held, new CoreConstant(CoreType.Text, role.Name, written.Span)], CoreType.Bool, call.Span);
    }
}
