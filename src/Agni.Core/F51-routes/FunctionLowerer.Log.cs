using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CorePrimitive LowerLog(CallSyntax syntax, List<CoreExpression> arguments, TextSpan span)
    {
        ArgumentSyntax[] written = [.. syntax.Arguments];
        var parts = new List<CoreExpression> { AsText(arguments[0], span) };
        for (int i = 1; i < arguments.Count && i < written.Length; i++)
        {
            string name = written[i].Label is { } label ? _file.Tree.TextOf(label) : "value" + i;
            parts.Add(new CoreConstant(CoreType.Text, name, arguments[i].Span));
            parts.Add(AsText(arguments[i], arguments[i].Span));
        }

        return new CorePrimitive(CoreOperation.WebLog, parts, CoreType.Nothing, span);
    }
}
