using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType SettingsSteps = ClrType.Runtime("Agni.Runtime", "SettingsSteps");

    private bool WriteSettings(CorePrimitive primitive)
    {
        if (!CoreSettings.Has(primitive.Operation))
        {
            return false;
        }

        foreach (CoreExpression argument in primitive.Arguments)
        {
            WriteOperand(argument, quiet: true);
        }

        _method.Call(_context.Runtime.Method(
            SettingsSteps,
            CoreSettings.Method(primitive.Operation),
            [.. primitive.Arguments.Select(static argument => CodeGenerator.ClrTypeOf(argument.Type))]));
        return true;
    }

    private MethodTarget SettingsStop() => _context.Program.Serves
        ? SiteMethod("StopSettings", ClrType.AgniText, _context.Library.SourceLocation)
        : _context.Runtime.Method(SettingsSteps, "Stop", ClrType.AgniText, _context.Library.SourceLocation);
}
