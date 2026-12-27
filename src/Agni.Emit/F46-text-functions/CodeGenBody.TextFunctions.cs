using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private bool WriteTextFunction(CorePrimitive primitive)
    {
        string? name = primitive.Operation switch
        {
            CoreOperation.TextTrim => "Trim",
            CoreOperation.TextToUpper => "ToUpper",
            CoreOperation.TextToLower => "ToLower",
            CoreOperation.TextFind => "Find",
            CoreOperation.TextSplit => "Split",
            CoreOperation.TextLines => "Lines",
            CoreOperation.TextReplace => "Replace",
            CoreOperation.TextJoin => "Join",
            CoreOperation.TextToInt => "ToInt",
            CoreOperation.TextToFloat => "ToFloat",
            _ => null,
        };
        if (name is null)
        {
            return false;
        }

        var parameters = new List<ClrType>();
        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteOperand(argument, quiet: true);
            parameters.Add(CodeGenerator.ClrTypeOf(argument.Type));
        }

        if (primitive.Operation == CoreOperation.TextJoin)
        {
            LoadLocation(_markedSpan ?? primitive.Span);
            parameters.Add(_context.Library.SourceLocation);
        }
        else if (CoreOperations.CanStop(primitive.Operation))
        {
            LoadLocation(primitive.Span);
            parameters.Add(_context.Library.SourceLocation);
        }

        if (primitive.Operation == CoreOperation.TextReplace)
        {
            LoadLocation(_markedSpan ?? primitive.Span);
            parameters.Add(_context.Library.SourceLocation);
        }

        _method.Call(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "AgniText"), name, [.. parameters]));
        return true;
    }
}
