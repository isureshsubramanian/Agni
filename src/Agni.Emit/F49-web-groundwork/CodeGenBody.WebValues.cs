using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private bool WriteWebValue(CorePrimitive primitive)
    {
        (string Owner, string Name)? target = primitive.Operation switch
        {
            CoreOperation.WebValueFits => ("WebValueChecks", "Fits"),
            CoreOperation.WebNow => ("WebValueChecks", "Now"),
            CoreOperation.SecretSame => ("SameSecret", "Same"),
            _ => null,
        };
        if (target is not { } method)
        {
            return false;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        _method.Call(_context.Runtime.Method(
            ClrType.Runtime("Agni.Runtime", method.Owner),
            method.Name,
            [.. primitive.Arguments.Select(static argument => CodeGenerator.ClrTypeOf(argument.Type))]));
        return true;
    }
}
