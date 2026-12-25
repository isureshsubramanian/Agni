using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType WebAddressParts = ClrType.Runtime("Agni.Runtime", "WebAddressParts");

    private static readonly ClrType CallAnswer = ClrType.Runtime("Agni.Runtime", "CallAnswer");

    private static readonly ClrType WebCalls = ClrType.Runtime("Agni.Web", "WebCalls");

    private bool WriteWebCall(CorePrimitive primitive)
    {
        if (!CoreWebCalls.Has(primitive.Operation))
        {
            return false;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        ClrType[] parameters = [.. primitive.Arguments.Select(static argument => CodeGenerator.ClrTypeOf(argument.Type))];
        switch (primitive.Operation)
        {
            case CoreOperation.WebAddressText:
                LoadLocation(primitive.Span);
                _method.Call(_context.Runtime.Method(WebAddressParts, "Build", [.. parameters, _context.Library.SourceLocation]));
                break;
            case CoreOperation.WebCall:
                LoadLocation(primitive.Span);
                _method.Call(_context.Runtime.Method(WebCalls, "Send", [.. parameters, _context.Library.SourceLocation]));
                break;
            default:
                _method.Call(_context.Runtime.Method(CallAnswer, CoreWebCalls.Method(primitive.Operation), parameters));
                break;
        }

        return true;
    }
}
