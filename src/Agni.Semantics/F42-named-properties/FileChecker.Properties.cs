using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType CheckPropertyCall(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expectedResult)
    {
        if (arguments.Length != function.Parameters.Count)
        {
            CheckArguments(call, function, arguments, argumentList);
            return AgniType.Error;
        }

        int before = _diagnostics.Count;
        var types = new AgniType?[arguments.Length];
        AgniType? item = null;
        SyntaxNode? itemFrom = null;
        foreach (int i in PropertyArgumentOrder(arguments))
        {
            SyntaxNode? value = TreeReader.FirstExpression(arguments[i]);
            if (value is null)
            {
                types[i] = AgniType.Error;
                continue;
            }

            AgniType? expected = item is null ? null : CollectionTypes.ListOf(item);
            if (expected is null && function == BuiltIns.Sort && expectedResult is { Kind: TypeKind.List } && IsEmptyListLiteral(value))
            {
                expected = expectedResult;
            }

            if (expected is null && IsEmptyListLiteral(value) && arguments.All(a => TreeReader.FirstExpression(a) is { } v && IsEmptyListLiteral(v)))
            {
                expected = CollectionTypes.ListOf(AgniType.IntType);
            }

            AgniType type = CheckValue(value, expected);
            types[i] = type;
            CheckArgumentLabel(arguments[i], function.Parameters[i], function);
            CheckArgumentMarker(arguments[i], value, type, function.Parameters[i], function);
            if (type.IsError)
            {
                continue;
            }

            if (type.Kind != TypeKind.List)
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    value.Span,
                    $"'{function.Name}' takes {(arguments.Length == 1 ? "a list" : "lists")}, such as List<Int>; this is {type}.");
                types[i] = AgniType.Error;
                continue;
            }

            if (item is null)
            {
                item = type.Element!;
                itemFrom = value;
                continue;
            }

            if (!ExpectType(CollectionTypes.ListOf(item), type, value, $"'{function.Name}' compares two lists with the same type of items; the other list is {CollectionTypes.ListOf(item)}"))
            {
                types[i] = AgniType.Error;
            }
        }

        if (item is null || itemFrom is null || types.Any(type => type is null || type.IsError)
            || _diagnostics.Count != before || !CheckPropertyItems(function, item, itemFrom))
        {
            return AgniType.Error;
        }

        _typeArguments[call] = [item];
        return function == BuiltIns.Sort ? CollectionTypes.ListOf(item) : AgniType.Bool;
    }

    private bool CheckPropertyItems(FunctionSymbol function, AgniType item, SyntaxNode at)
    {
        AgniType parameter = function.TypeParameters[0];
        TypeParameterLimit limit = parameter.Limit!;
        if (item.Kind == TypeKind.TypeParameter)
        {
            return CheckRequiredLimit(item, limit, at.Span, $"'{function.Name}'");
        }

        if (function == BuiltIns.Sort)
        {
            return CheckLimitArgument(parameter, item, at.Span);
        }

        if (ReportKeeperCompared(at, item))
        {
            return false;
        }

        if (ProvidesLimit(item, limit))
        {
            return true;
        }

        if (function == NamedProperties.IsSorted)
        {
            Report(
                DiagnosticCodes.TypeMismatch,
                at.Span,
                $"'is_sorted' needs a list whose items can be put in order: {NamedProperties.OrderedItems}. This is a List<{item}>. Values of type {item} have no '<='.");
        }
        else if (CollectionTypes.ContainsForeignObject(item))
        {
            Report(DiagnosticCodes.ForeignObjectCompared, at.Span, "'same_items' cannot compare opaque .NET objects.");
        }
        else if (CollectionTypes.ContainsSequence(item))
        {
            return CheckLimitArgument(parameter, item, at.Span);
        }
        else if (!CollectionTypes.CannotPrint(item) && CollectionTypes.ContainsTypeParameter(item))
        {
            Report(
                DiagnosticCodes.NotYetSupported,
                at.Span,
                $"'same_items' on a List<{item}> compares its items with '==', which is not supported for a value that contains a type parameter in this version of the compiler; this part was not checked.");
        }
        else
        {
            ReportNotYetSupported(
                at.Span,
                $"'same_items' on a List<{item}> compares its items with '==', and comparing two values of type {item} ({CollectionTypes.UndecidedPart(item, printing: false)}) is");
        }

        return false;
    }

    private static IEnumerable<int> PropertyArgumentOrder(SyntaxNode[] arguments)
    {
        var lists = new List<int>();
        var empty = new List<int>();
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode? value = TreeReader.FirstExpression(arguments[i]);
            if (value is null || value.Kind != SyntaxKind.ListExpression)
            {
                yield return i;
            }
            else if (IsEmptyListLiteral(value))
            {
                empty.Add(i);
            }
            else
            {
                lists.Add(i);
            }
        }

        foreach (int i in lists.Concat(empty))
        {
            yield return i;
        }
    }

    private static bool IsEmptyListLiteral(SyntaxNode value) =>
        value.Kind == SyntaxKind.ListExpression && !TreeReader.Expressions(value).Any();
}
