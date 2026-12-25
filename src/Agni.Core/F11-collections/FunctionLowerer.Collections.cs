using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CorePrimitive LowerList(SyntaxNode list, List<CoreStatement> into)
    {
        CoreType type = Names.TypeOf(_file.TypeOf(list));
        var parts = new List<Lowered>();
        foreach (SyntaxNode item in new CollectionSyntax(list).Elements)
        {
            parts.Add(LowerPart(item));
        }

        return new CorePrimitive(CoreOperation.ListMake, Combine(parts, into), type, list.Span);
    }

    private CorePrimitive LowerMap(SyntaxNode map, List<CoreStatement> into)
    {
        CoreType type = Names.TypeOf(_file.TypeOf(map));
        var parts = new List<Lowered>();
        foreach ((SyntaxNode key, SyntaxNode value) in new CollectionSyntax(map).Entries)
        {
            parts.Add(LowerPart(key));
            parts.Add(LowerPart(value));
        }

        return new CorePrimitive(CoreOperation.MapMake, Combine(parts, into), type, map.Span);
    }

    private CorePrimitive LowerIndex(SyntaxNode expression, List<CoreStatement> into)
    {
        SyntaxNode[] parts = [.. expression.ChildNodes().Where(n => SyntaxFacts.IsExpression(n.Kind))];
        if (TextMethods.IsText(_file.TypeOf(parts[0])))
        {
            return LowerTextIndex(expression, parts[0], parts[1], into);
        }

        SyntaxNode range = Unwrap(parts[1]);
        TextSpan at = expression.ChildToken(TokenKind.OpenBracket)?.Span ?? expression.Span;
        CoreType type = Names.TypeOf(_file.TypeOf(expression));
        if (range.Kind == SyntaxKind.BinaryExpression && new BinarySyntax(range).Operator.Kind == TokenKind.DotDot)
        {
            var ends = new BinarySyntax(range);
            List<CoreExpression> values = Combine([LowerPart(parts[0]), LowerPart(ends.Left), LowerPart(ends.Right)], into);
            return new CorePrimitive(CoreOperation.ListSlice, values, type, at) { Written = true };
        }

        List<CoreExpression> operands = Combine([LowerPart(parts[0]), LowerPart(parts[1])], into);
        return new CorePrimitive(CoreOperation.ListGet, operands, type, at) { Written = true };
    }

    private CorePrimitive LowerLength(SyntaxNode expression, List<CoreStatement> into)
    {
        var access = new FieldAccessSyntax(expression);
        CoreExpression target = LowerValue(access.Target, into);
        CoreOperation operation = target.Type.Kind switch
        {
            CoreTypeKind.Map => CoreOperation.MapLength,
            CoreTypeKind.Set => CoreOperation.SetLength,
            CoreTypeKind.Text => CoreOperation.TextLength,
            _ => CoreOperation.ListLength,
        };
        return new CorePrimitive(operation, [target], CoreType.IntType, access.Name.Span);
    }

    private CoreExpression LowerCollectionCall(SyntaxNode call, FunctionSymbol function, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        var access = new FieldAccessSyntax(syntax.Callee);
        SyntaxNode place = Unwrap(access.Target);
        CoreType type = Names.TypeOf(function.ReturnType);
        TextSpan at = access.Name.Span;
        if (!function.ChangesOwner)
        {
            var parts = new List<Lowered> { LowerPart(access.Target) };
            parts.AddRange(syntax.Arguments.Select(a => LowerPart(a.Value)));
            List<CoreExpression> values = Combine(parts, into);
            return function.Collection switch
            {
                CollectionOperation.ListContains => new CoreCall(CoreCollectionNames.ContainsFunction(values[0].Type), values, type, call.Span) { TypeArguments = CoreLowering.ParametersIn(values[0].Type) },
                CollectionOperation.MapGet => new CorePrimitive(CoreOperation.MapGet, values, type, at),
                CollectionOperation.MapContains => new CorePrimitive(CoreOperation.MapContains, values, type, at),
                CollectionOperation.SetContains => new CorePrimitive(CoreOperation.SetContains, values, type, at),
                CollectionOperation.ListJoin => new CorePrimitive(CoreOperation.TextJoin, values, type, at),
                CollectionOperation.ListGet => new CorePrimitive(CoreOperation.ListTryGet, values, type, at),
                _ => throw Unexpected(call, $"calls the collection function '{function.Name}', which has no core form"),
            };
        }

        var owner = new Lowered([], ReadPlace(place));
        List<Lowered> given = [.. syntax.Arguments.Select(a => LowerPart(a.Value))];
        List<CoreExpression> operands = syntax.Arguments.Any(static a => ChangesAnything(a.Value))
            ? Combine([owner, .. given], into)
            : [owner.Value, .. Combine(given, into)];
        CoreOperation operation = function.Collection switch
        {
            CollectionOperation.ListPush => CoreOperation.ListPush,
            CollectionOperation.SetAdd => CoreOperation.SetAdd,
            CollectionOperation.SetRemove => CoreOperation.SetRemove,
            CollectionOperation.ListSet => CoreOperation.ListSet,
            _ => CoreOperation.MapSet,
        };
        var result = new CorePrimitive(operation, operands, operands[0].Type, at) { Written = operation == CoreOperation.ListSet };
        if (place.Kind == SyntaxKind.FieldAccessExpression)
        {
            Rebuild(place, result, call.Span, into);
        }
        else
        {
            StoreName(place, result, call.Span, into);
        }

        return CallAlreadyDone;
    }

    private static bool ChangesAnything(SyntaxNode value) =>
        value.DescendantNodesAndSelf().Any(static n => n.Kind == SyntaxKind.AssignmentStatement)
        || value.DescendantTokens().Any(static t => t.Kind == TokenKind.MutKeyword);
}
