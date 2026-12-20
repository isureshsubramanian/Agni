using Agni.Core;
using Agni.Diagnostics;

namespace Agni.Emit;

public static class KeepersNotYetBuilt
{
    public static IReadOnlyList<Diagnostic> Check(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        if (program.DataTypes.FirstOrDefault(static d => d.IsKeeper) is not { } keeper)
        {
            return [];
        }

        TextSpan span = program.Source.Contains(keeper.Span) ? keeper.Span : new TextSpan(0, 0);
        return
        [
            new Diagnostic(
                DiagnosticCodes.NotYetSupported.Code,
                Severity.Error,
                $"The keeper '{keeper.Name}' cannot be turned into a .NET program in this version yet, so 'agni build', 'agni run' and 'agni test' stop here. 'agni check' and 'agni verify' work on this file.",
                new SourceLocation(program.Source, span)),
        ];
    }
}
