using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType CheckPropertyCall(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList)
    {
        if (arguments.Length != function.Parameters.Count)
        {
            CheckArguments(call, function, arguments, argumentList);
            return AgniType.Bool;
        }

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

        if (item is not null && itemFrom is not null)
        {
            CheckPropertyItems(function, item, itemFrom);
        }

        return AgniType.Bool;
    }

    private void CheckPropertyItems(FunctionSymbol function, AgniType item, SyntaxNode at)
    {
        if (item.IsError)
        {
            return;
        }

        if (ReferenceEquals(function, NamedProperties.IsSorted))
        {
            if (NamedProperties.IsOrdered(item))
            {
                return;
            }

            string why = NamedProperties.Unranged(item).Kind switch
            {
                TypeKind.Text => " Texts have no '<=', because the order of texts depends on language and country.",
                TypeKind.TypeParameter => $" '{item}' is a type parameter, and limiting a type parameter to types that can be put in order is not decided yet.",
                _ => $" Values of type {item} have no '<='.",
            };
            Report(
                DiagnosticCodes.TypeMismatch,
                at.Span,
                $"'is_sorted' needs a list whose items can be put in order with '<=': {NamedProperties.OrderedItems}. This is a List<{item}>.{why}");
            return;
        }

        if (item.Kind == TypeKind.Nothing)
        {
            Report(DiagnosticCodes.OperatorNotForType, at.Span, "'same_items' compares items with '==', which cannot compare Nothing values.");
            return;
        }

        if (CollectionTypes.CannotCompare(item))
        {
            ReportNotYetSupported(
                at.Span,
                $"'same_items' on a List<{item}> compares its items with '==', and comparing two values of type {item} ({CollectionTypes.UndecidedPart(item, printing: false)}) is");
        }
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
