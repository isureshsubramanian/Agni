using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static IEnumerable<CoreFunction> RefinementPromiseHelpers(CheckedFile refining, FunctionSymbol function, LiftedFunctions lifted)
    {
        if (function.InheritedPromises is not [{ SimpleModule: { } source, Member: var member }, ..])
        {
            yield break;
        }

        int requires = 0;
        int ensures = 0;
        foreach (PromiseSyntax promise in FunctionLowerer.PromisesOf(member))
        {
            string helper = FunctionLowerer.HelperName(FunctionLowerer.RefinementOwner(source, function, lifted.Names), !promise.IsRequires,
                promise.IsRequires ? ++requires : ++ensures);
            yield return new FunctionLowerer(source, lifted)
                .LowerPromiseHelper(member, null, helper, promise, refinementOldNodes: RefinementOldNodes(refining, function));
        }
    }

    private static (CheckedFile Source, SyntaxNode Node)[]? RefinementOldNodes(CheckedFile refining, FunctionSymbol function)
    {
        if (function.InheritedPromises is not [{ SimpleModule: { } simple, Member: var member }, ..])
        {
            return null;
        }

        return [.. FunctionLowerer.OldNodes(function).Select(node => (refining, node)),
            .. FunctionLowerer.OldNodes(member).Select(node => (simple, node))];
    }
}

internal sealed partial class FunctionLowerer
{
    internal static string RefinementOwner(CheckedFile source, FunctionSymbol function, CoreNames names) =>
        names.Function(function) + "$from$" + source.ModuleName;

    private static string RefinementPromiseText(CheckedFile source, PromiseSyntax promise) =>
        PromiseText(source, promise) + " (from " + source.ModuleName + ")";

    private static IEnumerable<CorePromise> DescribeRefinement(FunctionSymbol function, CoreNames names)
    {
        if (function.InheritedPromises is not [{ SimpleModule: { } source, Member: var member }, ..])
        {
            yield break;
        }

        int requires = 0;
        int ensures = 0;
        foreach (PromiseSyntax promise in PromisesOf(member))
        {
            yield return new CorePromise(
                promise.IsRequires ? CorePromiseKind.Requires : CorePromiseKind.Ensures,
                HelperName(RefinementOwner(source, function, names), !promise.IsRequires, promise.IsRequires ? ++requires : ++ensures),
                RefinementPromiseText(source, promise),
                function.NameSpan);
        }
    }

    private RequiresGroup? RefinementRequirements(FunctionSymbol function, IReadOnlyList<CoreType> typeArguments)
    {
        if (function.InheritedPromises is not [{ SimpleModule: { } source, Member: var member }, ..])
        {
            return null;
        }

        PromiseSyntax[] lines = [.. PromisesOf(member).Where(promise => promise.IsRequires)];
        return lines.Length == 0 ? null
            : new RequiresGroup(RefinementOwner(source, function, Names), lines, SkipReceiver: false, typeArguments, source, Names.Function(function));
    }

    private void AddRefinementEntryChecks(FunctionSymbol function, List<CoreLocal> parameters, List<CoreStatement> entry)
    {
        if (RefinementRequirements(function, _ownTypeArguments) is { } group)
        {
            CheckRequires([.. parameters.Select(parameter => new CoreRead(parameter, function.NameSpan))], function.NameSpan, entry, [group]);
        }
    }

    private void AddRefinementEnsures(FunctionSymbol function, List<CoreLocal> parameters, List<CoreStatement> prologue)
    {
        if (function.InheritedPromises is not [{ SimpleModule: { } source, Member: var member }, ..])
        {
            return;
        }

        for (int i = 0; i < parameters.Count; i++)
        {
            _bySymbol[member.Parameters[i]] = parameters[i];
        }

        CheckedFile refining = _file;
        try
        {
            _file = source;
            foreach (SyntaxNode old in OldNodes(member))
            {
                CoreExpression value = LowerValue(Expression(old), prologue);
                CoreLocal kept = Temporary(value.Type, function.NameSpan);
                prologue.Add(Set(kept, value, function.NameSpan));
                _oldTemporaries.Add(kept);
            }
        }
        finally
        {
            _file = refining;
        }

        int number = 0;
        foreach (PromiseSyntax promise in PromisesOf(member).Where(promise => !promise.IsRequires))
        {
            _ensuresLines.Add(new EnsuresLine(
                HelperName(RefinementOwner(source, function, Names), ensures: true, ++number),
                RefinementPromiseText(source, promise)));
        }
    }
}
