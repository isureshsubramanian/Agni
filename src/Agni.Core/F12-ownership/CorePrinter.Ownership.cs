using System.Text;

namespace Agni.Core;

public static partial class CorePrinter
{
    private static string ParameterText(CoreLocal parameter) => parameter.Kind switch
    {
        CoreLocalKind.MutParameter => "mut " + parameter.Name + ": " + parameter.Type,
        CoreLocalKind.OwnedParameter => "owned " + parameter.Name + ": " + parameter.Type,
        _ => parameter.Name + ": " + parameter.Type,
    };

    private static bool ReferenceExpression(StringBuilder text, CoreExpression expression)
    {
        if (expression is not CoreRef reference)
        {
            return false;
        }

        text.Append("(ref ").Append(reference.Local.Name).Append(')');
        return true;
    }
}
