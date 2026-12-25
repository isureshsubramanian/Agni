using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType SiteLinks = ClrType.Runtime("Agni.Runtime", "SiteLinks");

    private static readonly ClrType FileRoutes = ClrType.Runtime("Agni.Web", "FileRoutes");

    private bool WriteFileRoute(CorePrimitive primitive)
    {
        if (!CoreFileRoutes.Has(primitive.Operation))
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
            case CoreOperation.SiteLink:
                LoadLocation(primitive.Span);
                _method.Call(_context.Runtime.Method(SiteLinks, "Build", [.. parameters, _context.Library.SourceLocation]));
                break;
            case CoreOperation.FilesKeep:
                LoadLocation(primitive.Span);
                _method.Call(_context.Runtime.Method(FileRoutes, "KeepAsync", [.. parameters, _context.Library.SourceLocation]));
                break;
            case CoreOperation.FilesRemove:
                LoadLocation(primitive.Span);
                _method.Call(_context.Runtime.Method(FileRoutes, "Remove", [.. parameters, _context.Library.SourceLocation]));
                break;
            default:
                break;
        }

        return true;
    }
}
