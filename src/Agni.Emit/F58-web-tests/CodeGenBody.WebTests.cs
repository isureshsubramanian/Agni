using System.Reflection.Metadata;
using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType WebTestAnswerType = ClrType.Runtime("Agni.Runtime", "WebTestAnswer");

    private bool WriteWebTest(CorePrimitive primitive)
    {
        if (!CoreWebTests.Has(primitive.Operation))
        {
            return false;
        }

        if (primitive.Operation == CoreOperation.WebTestServer)
        {
            WriteTestServer(primitive);
            return true;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        ClrType[] parameters = [.. primitive.Arguments.Select(static argument => CodeGenerator.ClrTypeOf(argument.Type))];
        switch (primitive.Operation)
        {
            case CoreOperation.WebTestVisitor:
                CallWebTests("Visitor", primitive, parameters);
                break;
            case CoreOperation.WebTestPretend:
                CallWebTests("Pretend", primitive, parameters);
                break;
            case CoreOperation.WebTestSend:
                CallWebTests("SendAsync", primitive, parameters);
                break;
            default:
                _method.Call(_context.Runtime.Method(WebTestAnswerType, CoreWebTests.Method(primitive.Operation), parameters));
                break;
        }

        return true;
    }

    private void WriteTestServer(CorePrimitive primitive)
    {
        if (primitive.Arguments is [var settings])
        {
            WriteExpression(settings);
            ClrType type = CodeGenerator.ClrTypeOf(settings.Type);
            if (type.IsValueType)
            {
                _method.Box(type);
            }
        }
        else
        {
            _method.Emit(ILOpCode.Ldnull);
        }

        bool asked = _context.Program.Routes.Any(static route => route.Shape.Inputs.Any(static input => input.Source == WebInputSource.Service
            && input.Key == Agni.Semantics.DatabaseTypes.DatabaseName));
        Agni.Semantics.DatabaseSettings? database = asked ? _context.Program.Database : null;
        _method.LoadText(database is null ? string.Empty : CoreDatabaseNames.Engine(database.Engine));
        _method.LoadText((database?.Description is { } description ? description with { Structure = null } : null)?.ToText() ?? string.Empty);
        CallWebTests("StartAsync", primitive, [ClrType.AnyObject, ClrType.AgniText, ClrType.AgniText]);
    }

    private void CallWebTests(string name, CorePrimitive primitive, ClrType[] parameters)
    {
        LoadLocation(primitive.Span);
        _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Web", "WebTests"), name, [.. parameters, _context.Library.SourceLocation]));
    }
}
