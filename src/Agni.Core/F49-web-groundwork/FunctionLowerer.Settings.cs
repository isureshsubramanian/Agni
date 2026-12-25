using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreCall LowerSettings(SyntaxNode call, SettingsCall settings) =>
        new(SettingsReader.Make(settings.Type, Names, _lifted.Functions), [], TypeOf(call), call.Span);
}
