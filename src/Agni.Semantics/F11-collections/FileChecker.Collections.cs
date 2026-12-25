using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType CheckListLiteral(SyntaxNode list, AgniType? expected, SyntaxNode? annotation = null)
    {
        SyntaxNode[] items = [.. TreeReader.Expressions(list)];
        if (expected is { IsError: true })
        {
            CheckQuietly(items);
            return AgniType.Error;
        }

        if (items.Length == 0)
        {
            if (expected is { Kind: TypeKind.List })
            {
                return expected;
            }

            if (expected is { Kind: TypeKind.Map })
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    list.Span,
                    $"A {expected} is expected here, and an empty map is written [:]; [] is an empty list.",
                    fixes: [new SuggestedFix("Write '[:]'", [new TextEdit(Location(list.Span), "[:]")], isMachineSafe: true)]);
                return AgniType.Error;
            }

            if (expected is null)
            {
                Report(
                    DiagnosticCodes.CollectionTypeNotKnown,
                    list.Span,
                    "Agni cannot tell what kind of items this empty list holds. "
                        + MissingContextAdvice("Write the type where the list is kept, as in 'var names: List<Text> = []'.", "[]", CollectionTypes.ListOf(AgniType.Text)));
                return AgniType.Error;
            }

            Report(DiagnosticCodes.TypeMismatch, list.Span, $"{Capitalised(WithArticle(expected))} is expected here, but this is an empty list.");
            return AgniType.Error;
        }

        AgniType? soft = null;
        if (_softLiterals.Remove(list) && expected is { Kind: TypeKind.List, Element: { } softElement })
        {
            soft = softElement;
            expected = null;
        }

        if (expected is not null && expected.Kind != TypeKind.List)
        {
            if (expected.Kind == TypeKind.Option && expected.Element is { Kind: TypeKind.List } inner)
            {
                expected = inner;
            }
            else
            {
                AgniType made = CheckListLiteral(list, null);
                if (!made.IsError)
                {
                    ExpectType(expected, made, list, $"{Capitalised(WithShownArticle(expected))} is expected here");
                }

                return AgniType.Error;
            }
        }

        AgniType? element = expected?.Element;
        bool inferred = element is null;
        var later = new List<(SyntaxNode Item, AgniType Type)>();
        bool broken = false;
        int firstError = _diagnostics.Count;
        foreach (SyntaxNode item in element is null ? items.OrderBy(NeedsCollectionContext).ToArray() : items)
        {
            AgniType? hint = inferred ? JoinHint(element ?? soft) : element;
            if (inferred)
            {
                MarkSoftLiteral(item, hint);
            }

            AgniType type = CheckValue(item, hint);
            if (type.IsError)
            {
                broken = true;
                continue;
            }

            if (element is null)
            {
                element = type;
                continue;
            }

            if (inferred)
            {
                later.Add((item, type));
            }
            else if (!ExpectType(element, type, item, $"This list holds {ShownType(element)} items"))
            {
                broken = true;
            }
        }

        if (element is not null && later.Count > 0)
        {
            element = PlainJoin(later.Select(l => l.Type).Append(element)) ?? element;
            foreach ((SyntaxNode item, AgniType type) in later)
            {
                broken |= !WidensTo(element, type) && !ExpectType(element, type, item, $"This list holds {ShownType(element)} items");
            }
        }

        if (broken && annotation is not null && items.Length > 1 && _diagnostics.Count == firstError + items.Length
            && _diagnostics.Skip(firstError).All(d => d.Code == DiagnosticCodes.TypeMismatch.Code)
            && TypeOfRecorded(items[0]) is { IsError: false } actual && items.All(item => TypeOfRecorded(item) == actual))
        {
            _diagnostics.RemoveRange(firstError, items.Length);
            TextSpan at = annotation.ChildNode(SyntaxKind.TypeArgumentList)?.ChildNode(SyntaxKind.TypeReference)?.Span ?? annotation.Span;
            Report(DiagnosticCodes.TypeMismatch, at,
                $"This list is declared to hold {element} items, but all its items are {actual}.",
                [Related(items[0].Span, $"this item is {actual}"), Related(items[1].Span, $"this item is also {actual}")]);
        }

        return element is null || broken ? AgniType.Error : CollectionTypes.ListOf(element);
    }

    private bool NeedsCollectionContext(SyntaxNode expression)
    {
        SyntaxNode value = TreeReader.Unwrap(expression);
        if (string.Equals(TextOf(value), "None", StringComparison.Ordinal))
        {
            return true;
        }

        if (value.Kind == SyntaxKind.ListExpression)
        {
            SyntaxNode[] items = [.. TreeReader.Expressions(value)];
            return items.Length == 0 || items.All(NeedsCollectionContext);
        }

        return false;
    }

    private AgniType CheckMapLiteral(SyntaxNode map, AgniType? expected)
    {
        SyntaxNode[] entries = [.. map.ChildNodes().Where(n => n.Kind == SyntaxKind.MapEntry)];
        if (expected is { IsError: true })
        {
            foreach (SyntaxNode entry in entries)
            {
                CheckQuietly([.. TreeReader.Expressions(entry)]);
            }

            return AgniType.Error;
        }

        if (expected is { Kind: TypeKind.Option, Element.Kind: TypeKind.Map })
        {
            expected = expected.Element;
        }

        AgniType? softKey = null;
        AgniType? softValue = null;
        if (_softLiterals.Remove(map) && entries.Length > 0 && expected is { Kind: TypeKind.Map } softMap)
        {
            softKey = softMap.Key;
            softValue = softMap.Element;
            expected = null;
        }

        if (entries.Length == 0)
        {
            if (expected is { Kind: TypeKind.Map })
            {
                return expected;
            }

            if (expected is { Kind: TypeKind.List })
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    map.Span,
                    $"A {expected} is expected here, and an empty list is written []; [:] is an empty map.",
                    fixes: [new SuggestedFix("Write '[]'", [new TextEdit(Location(map.Span), "[]")], isMachineSafe: true)]);
                return AgniType.Error;
            }

            if (expected is null)
            {
                Report(
                    DiagnosticCodes.CollectionTypeNotKnown,
                    map.Span,
                    "Agni cannot tell what keys and values this empty map holds. "
                        + MissingContextAdvice("Write the type where the map is kept, as in 'var prices: Map<Text, Int> = [:]'.", "[:]", CollectionTypes.MapOf(AgniType.Text, AgniType.IntType)));
                return AgniType.Error;
            }

            Report(DiagnosticCodes.TypeMismatch, map.Span, $"{Capitalised(WithArticle(expected))} is expected here, but this is an empty map.");
            return AgniType.Error;
        }

        if (expected is not null && expected.Kind != TypeKind.Map)
        {
            AgniType made = CheckMapLiteral(map, null);
            if (!made.IsError)
            {
                ExpectType(expected, made, map, $"{Capitalised(WithArticle(expected))} is expected here");
            }

            return AgniType.Error;
        }

        AgniType? key = expected?.Key;
        AgniType? value = expected?.Element;
        List<(SyntaxNode Part, AgniType Type)>? laterKeys = key is null ? [] : null;
        List<(SyntaxNode Part, AgniType Type)>? laterValues = value is null ? [] : null;
        bool broken = false;
        foreach (SyntaxNode entry in entries)
        {
            SyntaxNode[] parts = [.. TreeReader.Expressions(entry)];
            if (parts.Length != 2)
            {
                CheckQuietly(parts);
                broken = true;
                continue;
            }

            broken |= !CheckEntryPart(parts[0], ref key, "keys", laterKeys, softKey);
            broken |= !CheckEntryPart(parts[1], ref value, "values", laterValues, softValue);
        }

        broken |= !JoinEntryParts(ref key, "keys", laterKeys);
        broken |= !JoinEntryParts(ref value, "values", laterValues);

        if (broken || key is null || value is null)
        {
            return AgniType.Error;
        }

        if (ReportSecretKey(key, entries[0].Span, "a key of a map"))
        {
            return AgniType.Error;
        }

        if (!CollectionTypes.IsKeyType(key))
        {
            ReportNotYetSupported(entries[0].Span, $"A map whose keys are {key} (keys may be Int, Text, Byte, Bool or range types based on those types; which other types may be keys is not decided yet) is");
            return AgniType.Error;
        }

        return CollectionTypes.MapOf(key, value);
    }

    private bool CheckEntryPart(SyntaxNode part, ref AgniType? slot, string role, List<(SyntaxNode Part, AgniType Type)>? later, AgniType? soft)
    {
        AgniType? hint = later is null ? slot : JoinHint(slot ?? soft);
        if (later is not null)
        {
            MarkSoftLiteral(part, hint);
        }

        AgniType type = CheckValue(part, hint);
        if (type.IsError)
        {
            return false;
        }

        if (slot is null)
        {
            slot = type;
            return true;
        }

        if (later is not null)
        {
            later.Add((part, type));
            return true;
        }

        return ExpectType(slot, type, part, $"The {role} of this map are {slot}");
    }

    private bool JoinEntryParts(ref AgniType? slot, string role, List<(SyntaxNode Part, AgniType Type)>? later)
    {
        if (slot is null || later is not { Count: > 0 })
        {
            return true;
        }

        AgniType joined = PlainJoin(later.Select(l => l.Type).Append(slot)) ?? slot;
        slot = joined;
        bool fine = true;
        foreach ((SyntaxNode part, AgniType type) in later)
        {
            fine &= WidensTo(joined, type) || ExpectType(joined, type, part, $"The {role} of this map are {joined}");
        }

        return fine;
    }

    private void CheckQuietly(IEnumerable<SyntaxNode> expressions)
    {
        foreach (SyntaxNode expression in expressions)
        {
            CheckValue(expression);
        }
    }

    private AgniType CheckIndex(SyntaxNode expression)
    {
        SyntaxNode[] parts = [.. TreeReader.Expressions(expression)];
        if (parts.Length != 2 || parts.Any(TreeReader.IsAlreadyReported))
        {
            CheckQuietly(parts.Where(p => !TreeReader.IsAlreadyReported(p)));
            return AgniType.Error;
        }

        SyntaxNode target = parts[0];
        SyntaxNode index = parts[1];
        SyntaxNode range = TreeReader.Unwrap(index);
        bool isRange = range.Kind == SyntaxKind.BinaryExpression && TreeReader.OperatorToken(range) is { Kind: TokenKind.DotDot };
        AgniType targetType = CheckValue(target);
        if (isRange)
        {
            foreach (SyntaxNode end in TreeReader.Expressions(range))
            {
                ExpectType(AgniType.IntType, CheckValue(end), end, "The ends of a range are Int");
            }

            _types[range] = AgniType.Error;
        }
        else
        {
            AgniType indexType = CheckValue(index);
            if (targetType.Kind == TypeKind.List)
            {
                ExpectType(AgniType.IntType, indexType, index, "A list index is an Int");
            }
            else if (TextMethods.IsText(targetType))
            {
                ExpectType(AgniType.IntType, indexType, index, "A position in a text is an Int");
            }
        }

        if (targetType.IsError || ReportUnhandledOperand(target, targetType, "Reading an item with '[ ]'"))
        {
            return AgniType.Error;
        }

        if (TextMethods.IsText(targetType))
        {
            return AgniType.Text;
        }

        if (targetType.Kind == TypeKind.Map)
        {
            ReportNotYetSupported(expression.Span, "Reading a map with '[ ]' (use '.get(key)', which gives an absent value when the key is missing) is");
            return AgniType.Error;
        }

        if (targetType.Kind != TypeKind.List)
        {
            SyntaxToken open = expression.ChildToken(TokenKind.OpenBracket)!;
            Report(DiagnosticCodes.OperatorNotForType, open.Span, $"'[ ]' reads an item of a list; this is {WithArticle(targetType)}.");
            return AgniType.Error;
        }

        return isRange ? targetType : targetType.Element!;
    }

    private AgniType CheckCollectionField(SyntaxNode expression, SyntaxToken nameToken, AgniType targetType)
    {
        string name = TextOf(nameToken);
        if (string.Equals(name, CollectionTypes.LengthName, StringComparison.Ordinal))
        {
            return AgniType.IntType;
        }

        string message = CollectionTypes.FindMethod(targetType, name) is not null
            ? $"'{name}' is a function of {WithArticle(targetType)}; call it with brackets: '.{name}(...)'."
            : $"{Capitalised(WithArticle(targetType))} has nothing named '{name}'. It has {CollectionTypes.MethodList(targetType)}.";
        Report(DiagnosticCodes.UnknownField, nameToken.Span, message);
        return AgniType.Error;
    }

    private AgniType CheckCollectionCall(SyntaxNode call, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType receiverType)
    {
        string name = TextOf(nameToken);
        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        if (string.Equals(name, CollectionTypes.LengthName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.NotAFunction,
                argumentList?.Span ?? nameToken.Span,
                $"'length' is the number of items, read without brackets: '{TextOf(receiver)}.length'.",
                fixes: argumentList is null ? null : [new SuggestedFix("Remove the brackets", [new TextEdit(Location(argumentList.Span), string.Empty)], isMachineSafe: arguments.Length == 0)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        FunctionSymbol? method = CollectionTypes.FindMethod(receiverType, name);
        if (method is null)
        {
            if (receiverType.Kind == TypeKind.Set && name is "push" or "add" or "remove" or "set" or "get")
            {
                ReportNotYetSupported(nameToken.Span, $"'.{name}()' on a set (a set is made once from a list with 'Set(items)'; changing a set is not decided yet) is");
            }
            else if (string.Equals(name, CollectionTypes.JoinName, StringComparison.Ordinal))
            {
                Report(DiagnosticCodes.TypeMismatch, nameToken.Span, $"'.join(separator)' works on a List<Text>; this value is {receiverType}.");
            }
            else
            {
                Report(DiagnosticCodes.UnknownName, nameToken.Span, $"{Capitalised(WithArticle(receiverType))} has no function '{name}'. It has {CollectionTypes.MethodList(receiverType)}.");
            }

            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        _symbols[call] = method;
        if (call.ChildNodes().FirstOrDefault() is { } callee)
        {
            _symbols[callee] = method;
        }

        CheckMutMemberCall(call, method);
        CheckArguments(call, method, arguments, argumentList);
        if (method.Collection == CollectionOperation.ListContains && CollectionTypes.ContainsForeignObject(receiverType.Element!))
        {
            Report(DiagnosticCodes.ForeignObjectCompared, nameToken.Span, "List membership cannot compare opaque .NET objects.");
            return AgniType.Error;
        }

        if (method.Collection == CollectionOperation.ListContains && ReportSecretCompared(nameToken, receiverType.Element!, receiverType.Element!))
        {
            return AgniType.Error;
        }

        if (method.Collection == CollectionOperation.ListContains && ReportKeeperCompared(nameToken, receiverType.Element!))
        {
            return AgniType.Error;
        }

        if (method.Collection == CollectionOperation.ListContains && CollectionTypes.CannotCompare(receiverType.Element!))
        {
            if (!CollectionTypes.CannotPrint(receiverType.Element!) && CollectionTypes.ContainsTypeParameter(receiverType.Element!))
            {
                Report(
                    DiagnosticCodes.NotYetSupported,
                    nameToken.Span,
                    $"'.contains()' on a {receiverType} is not supported for a value that contains a type parameter in this version of the compiler; this part was not checked.");
                return AgniType.Error;
            }

            ReportNotYetSupported(nameToken.Span, $"'.contains()' on a list of {receiverType.Element} (it needs '==' on the items, and {CollectionTypes.UndecidedPart(receiverType.Element!, printing: false)}) is");
            return AgniType.Error;
        }

        return method.ReturnType;
    }
}
