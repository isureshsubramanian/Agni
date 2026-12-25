using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private const string SiteName = "Agni.Web.WebSite";

    private const string ServeName = "ServeAsync";

    private const int ServeParts = 2;

    private bool WriteServe(CorePrimitive primitive)
    {
        if (primitive.Operation != CoreOperation.WebServe)
        {
            return false;
        }

        int first = primitive.Arguments.Count == 1 && primitive.Arguments[0].Type.Kind != CoreTypeKind.Database ? 1 : 0;
        for (int i = 0; i < ServeParts; i++)
        {
            if (i < first || i >= first + primitive.Arguments.Count)
            {
                _method.Emit(System.Reflection.Metadata.ILOpCode.Ldnull);
                continue;
            }

            CoreExpression argument = primitive.Arguments[i - first];
            WriteExpression(argument);
            ClrType type = CodeGenerator.ClrTypeOf(argument.Type);
            if (type.IsValueType)
            {
                _method.Box(type);
            }
        }

        CallChecked(SiteMethod(ServeName, ClrType.AnyObject, ClrType.AnyObject, _context.Library.SourceLocation), primitive.Span);
        return true;
    }

    private MethodTarget SiteMethod(string name, params ClrType[] parameters)
    {
        ReferenceCatalog catalog = _context.Catalog ?? throw new InvalidOperationException("The code generator needs the reference libraries to start the web server.");
        ClrType site = Found(catalog.FindType(SiteName), "The web library has no " + SiteName + ".");
        return Found(catalog.FindMethod(site, name, parameters), "The web library has no " + name + ".");
    }

    private static T Found<T>(Outcome<T> outcome, string missing) where T : class =>
        outcome.Succeeded ? outcome.Value : throw new InvalidOperationException(missing + " " + string.Join(" ", outcome.Problems));
}
