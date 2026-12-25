using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private const string SiteName = "Agni.Web.WebSite";

    private const string ServeName = "ServeAsync";

    private const int ServeParts = 2;

    private static readonly ClrType ProgramLogType = ClrType.Runtime("Agni.Runtime", "ProgramLog");

    private bool WriteServe(CorePrimitive primitive)
    {
        if (primitive.Operation == CoreOperation.WebLog)
        {
            WriteLog(primitive);
            return true;
        }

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

    private void WriteLog(CorePrimitive primitive)
    {
        WriteExpression(primitive.Arguments[0]);
        _method.LoadInt32(primitive.Arguments.Count - 1);
        _method.NewArray(ClrType.AgniText);
        for (int i = 1; i < primitive.Arguments.Count; i++)
        {
            _method.Emit(System.Reflection.Metadata.ILOpCode.Dup);
            _method.LoadInt32(i - 1);
            WriteExpression(primitive.Arguments[i]);
            _method.Emit(System.Reflection.Metadata.ILOpCode.Stelem_ref);
        }

        _method.Call(_context.Runtime.Method(ProgramLogType, "Write", ClrType.AgniText, ClrType.ArrayOf(ClrType.AgniText)));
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
