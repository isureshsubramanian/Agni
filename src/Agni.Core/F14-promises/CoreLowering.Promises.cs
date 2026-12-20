using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static IEnumerable<CoreFunction> PromiseHelpers(CheckedFile file, FunctionSymbol function, DataTypeSymbol? owner, string name, CoreNames names)
    {
        int requires = 0;
        int ensures = 0;
        foreach (PromiseSyntax promise in FunctionLowerer.PromisesOf(function))
        {
            int number = promise.IsRequires ? ++requires : ++ensures;
            string helper = FunctionLowerer.HelperName(name, !promise.IsRequires, number);
            yield return new FunctionLowerer(file, new LiftedFunctions(names)).LowerPromiseHelper(function, owner, helper, promise, refinementOldNodes: RefinementOldNodes(file, function));
        }
    }
}
