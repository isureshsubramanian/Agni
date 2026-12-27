using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private string SpecializeNothing(FunctionSymbol function, CoreType[] arguments)
    {
        string name = Names.Function(function);
        if (!arguments.Contains(CoreType.Nothing) || function.Declaration is not { Kind: SyntaxKind.FunctionDeclaration } declaration)
        {
            return name;
        }

        HashSet<AgniType> nothing = [.. function.TypeParameters.Where((_, i) => arguments[i] == CoreType.Nothing)];
        HashSet<AgniType> withSimple = [.. nothing,
            .. function.InheritedPromises.Where(static p => p.SimpleModule is not null).Select(static p => p.Member).Distinct()
                .SelectMany(member => member.TypeParameters.Where((_, i) => arguments[i] == CoreType.Nothing))];
        string original = name;
        name += "$nothing$" + string.Join("$", function.TypeParameters.Where(nothing.Contains).Select(static t => t.Name));
        for (int i = 0; i < arguments.Length; i++)
        {
            if (arguments[i] == CoreType.Nothing)
            {
                arguments[i] = CoreType.IntType;
            }
        }

        CheckedFile file = Names.FileOf(function) ?? _file;
        CoreNames names = Names.WithNothing(withSimple);
        if (_lifted.Specializations.TryAdd(name, (file, names)))
        {
            LiftedFunctions lifted = _lifted.WithNames(names);
            lifted.Functions.Add(new FunctionLowerer(file, lifted).LowerFunction(declaration, function, name) with { SpecializedFrom = original });
            int requires = 0;
            int ensures = 0;
            foreach (PromiseSyntax promise in PromisesOf(function))
            {
                int number = promise.IsRequires ? ++requires : ++ensures;
                string helper = HelperName(name, !promise.IsRequires, number);
                lifted.Functions.Add(new FunctionLowerer(file, lifted).LowerPromiseHelper(
                    function, null, helper, promise, refinementOldNodes: CoreLowering.RefinementOldNodes(file, function)));
            }

            lifted.Functions.AddRange(CoreLowering.RefinementPromiseHelpers(file, function, lifted, name));
            _lifted.Functions.AddRange(lifted.Functions.Select(f =>
                f.DeclaringModule is null ? f with { DeclaringModule = file.ModuleName } : f));
        }

        return name;
    }
}
