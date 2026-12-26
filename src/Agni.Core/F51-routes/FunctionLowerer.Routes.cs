using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private bool IsExposed(FunctionSymbol function) =>
        function.IsPublic || _file.Routes.Any(route => ReferenceEquals(route.Function, function)) || ReferenceEquals(_file.AccountMessage?.Function, function);
}
