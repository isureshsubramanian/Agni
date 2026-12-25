using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CorePrimitive LowerWebAddress(SyntaxNode literal, List<CoreStatement> into)
    {
        WebAddressShape shape = AddressShape(literal);
        Dictionary<SyntaxNode, CoreExpression> values = LowerInOrder([.. shape.Parts.Select(static p => p.Value).OfType<SyntaxNode>()], into);
        (CoreExpression site, CoreExpression pieces, CoreExpression query) = AddressParts(shape, values, literal.Span);
        return new CorePrimitive(CoreOperation.WebAddressText, [site, pieces, query], CoreType.Text, literal.Span);
    }

    private WebAddressShape AddressShape(SyntaxNode literal) =>
        _file.WebCalls.Addresses.TryGetValue(literal, out WebAddressShape? shape) ? shape : throw Unexpected(literal, "is an address of another site that was not checked");

    private Dictionary<SyntaxNode, CoreExpression> LowerInOrder(IReadOnlyList<SyntaxNode> nodes, List<CoreStatement> into)
    {
        SyntaxNode[] ordered = [.. nodes.OrderBy(static n => n.Span.Start)];
        List<CoreExpression> lowered = Combine([.. ordered.Select(LowerPart)], into);
        var values = new Dictionary<SyntaxNode, CoreExpression>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < ordered.Length; i++)
        {
            values[ordered[i]] = lowered[i];
        }

        return values;
    }

    private (CoreExpression Site, CoreExpression Pieces, CoreExpression Query) AddressParts(WebAddressShape shape, Dictionary<SyntaxNode, CoreExpression> values, TextSpan at)
    {
        CoreExpression Joined(IReadOnlyList<WebAddressPart> parts)
        {
            CoreExpression[] shown = [.. parts.Select(part => part.Value is { } value
                ? AsText(values[value], value.Span)
                : new CoreConstant(CoreType.Text, part.Written ?? string.Empty, at))];
            return shown.Length switch
            {
                0 => new CoreConstant(CoreType.Text, string.Empty, at),
                1 => shown[0],
                _ => new CorePrimitive(CoreOperation.Concat, shown, CoreType.Text, at),
            };
        }

        CoreExpression[] pieces = [.. shape.Pieces.Select(Joined)];
        CoreExpression[] query = [.. shape.Query.SelectMany(pair => new[] { new CoreConstant(CoreType.Text, pair.Name, at), Joined(pair.Value) })];
        return (
            new CoreConstant(CoreType.Text, shape.Site, at),
            new CorePrimitive(CoreOperation.ListMake, pieces, CoreWebCalls.PartsType, at),
            new CorePrimitive(CoreOperation.ListMake, query, CoreWebCalls.PartsType, at));
    }

    private CoreRead LowerWebCall(SyntaxNode expression, SyntaxNode call, WebCallUse use, List<CoreStatement> into)
    {
        TextSpan at = call.Span;
        WebAddressShape shape = AddressShape(use.Address);
        SyntaxNode[] nodes = [.. shape.Parts.Select(static p => p.Value).OfType<SyntaxNode>(), .. new[] { use.Body, use.Bearer }.OfType<SyntaxNode>()];
        Dictionary<SyntaxNode, CoreExpression> values = LowerInOrder(nodes, into);
        (CoreExpression site, CoreExpression pieces, CoreExpression query) = AddressParts(shape, values, use.Address.Span);
        CoreType result = Names.TypeOf(BuiltInTypes.ResultOf(use.Answer, BuiltInTypes.CallError));
        CoreLocal given = Temporary(result, at);
        CoreExpression bearer = use.Bearer is { } key ? values[key] : new CoreConstant(CoreType.Text, string.Empty, at);
        CoreExpression hasBearer = new CoreConstant(CoreType.Bool, use.Bearer is not null, at);
        if (use.Body is not { } body || use.BodyType is not { } bodyType)
        {
            into.AddRange(Called(use, result, given, [WebText(use.Method, at), site, pieces, query, bearer, hasBearer, WebText(string.Empty, at), new CoreConstant(CoreType.Bool, false, at)], expression.Span, at));
            return new CoreRead(given, at);
        }

        CoreType written = Names.TypeOf(BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError));
        CoreRead json = Hold(new CoreCall(_lifted.Json.To(bodyType), [values[body]], written, body.Span), body.Span, into);
        CoreExpression text = new CoreGetField(json, BuiltInTypes.Ok, 0, CoreType.Text, body.Span);
        into.Add(new CoreIf(
            new CoreIsCase(json, BuiltInTypes.Ok, at),
            Called(use, result, given, [WebText(use.Method, at), site, pieces, query, bearer, hasBearer, text, new CoreConstant(CoreType.Bool, true, at)], expression.Span, at),
            [Set(given, Failed(result, "NotSent", at), at)],
            at));
        return new CoreRead(given, at);
    }

    private List<CoreStatement> Called(WebCallUse use, CoreType result, CoreLocal given, CoreExpression[] arguments, TextSpan waitAt, TextSpan at)
    {
        var steps = new List<CoreStatement>();
        CoreLocal answer = Temporary(CoreType.Text, at);
        steps.Add(Set(answer, new CoreAwait(new CorePrimitive(CoreOperation.WebCall, arguments, CoreType.Text, at), waitAt), at));
        CoreRead read = new(answer, at);
        CoreLocal kind = Temporary(CoreType.IntType, at);
        steps.Add(Set(kind, new CorePrimitive(CoreOperation.WebAnswerKind, [read], CoreType.IntType, at), at));
        CoreExpression Is(long value) => new CorePrimitive(CoreOperation.Equal, [new CoreRead(kind, at), new CoreConstant(CoreType.IntType, value, at)], CoreType.Bool, at);
        CoreExpression status = new CoreConstruct(
            Names.TypeOf(BuiltInTypes.CallError),
            BuiltInTypes.StatusCase,
            [new CorePrimitive(CoreOperation.WebAnswerStatus, [read], CoreType.IntType, at)],
            at);
        List<CoreStatement> others =
        [
            new CoreIf(Is(CallAnswer.Status), [Set(given, new CoreConstruct(result, BuiltInTypes.Err, [status], at), at)],
            [
                new CoreIf(Is(CallAnswer.TimedOut), [Set(given, Failed(result, "TimedOut", at), at)],
                [
                    new CoreIf(Is(CallAnswer.Unreachable), [Set(given, Failed(result, "Unreachable", at), at)],
                    [
                        new CoreIf(Is(CallAnswer.BadAnswer), [Set(given, Failed(result, "BadAnswer", at), at)], [Set(given, Failed(result, "NotSent", at), at)], at),
                    ], at),
                ], at),
            ], at),
        ];
        steps.Add(new CoreIf(Is(CallAnswer.Answered), Answered(use, result, given, read, at), others, at));
        return steps;
    }

    private List<CoreStatement> Answered(WebCallUse use, CoreType result, CoreLocal given, CoreRead answer, TextSpan at)
    {
        if (Names.TypeOf(use.Answer) == CoreType.Nothing)
        {
            return [Set(given, new CoreConstruct(result, BuiltInTypes.Ok, [], at), at)];
        }

        var steps = new List<CoreStatement>();
        CoreType read = Names.TypeOf(BuiltInTypes.ResultOf(use.Answer, BuiltInTypes.JsonError));
        CoreRead parsed = Hold(
            new CoreCall(
                _lifted.Json.From(use.Answer),
                [
                    new CorePrimitive(CoreOperation.WebAnswerBody, [answer], CoreType.Text, at),
                    new CoreConstant(CoreType.IntType, JsonTypes.UsualMost, at),
                    new CoreConstant(CoreType.Bool, true, at),
                ],
                read,
                at),
            at,
            steps);
        steps.Add(new CoreIf(
            new CoreIsCase(parsed, BuiltInTypes.Ok, at),
            [Set(given, new CoreConstruct(result, BuiltInTypes.Ok, [new CoreGetField(parsed, BuiltInTypes.Ok, 0, Names.TypeOf(use.Answer), at)], at), at)],
            [Set(given, Failed(result, "BadAnswer", at), at)],
            at));
        return steps;
    }

    private CoreConstruct Failed(CoreType result, string kind, TextSpan at) =>
        new(result, BuiltInTypes.Err, [new CoreConstruct(Names.TypeOf(BuiltInTypes.CallError), kind, [], at)], at);

    private static CoreConstant WebText(string value, TextSpan at) => new(CoreType.Text, value, at);
}
