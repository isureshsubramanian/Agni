using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreExpression LowerWebTest(SyntaxNode call, WebTestUse use, List<CoreStatement> into)
    {
        TextSpan at = call.Span;
        Dictionary<SyntaxNode, CoreExpression> values = LowerInOrder([.. new[] { use.Target, use.Email, use.Fresh, use.Text }.OfType<SyntaxNode>()], into);
        CoreExpression target = values[use.Target ?? throw Unexpected(call, "is a web test step without a value in front")];
        if (ReferenceEquals(use.Function, WebTestFunctions.Read))
        {
            return ReadTestAnswer(call, use.Answer!, TestAnswerPart(target, 1, at));
        }

        if (ReferenceEquals(use.Function, WebTestFunctions.Problem))
        {
            return ReadTestAnswer(call, BuiltInTypes.TestProblem, new CorePrimitive(CoreOperation.WebTestProblem, [TestAnswerPart(target, 1, at)], CoreType.Text, at));
        }

        if (ReferenceEquals(use.Function, WebTestFunctions.Header))
        {
            return LowerTestHeader(call, TestAnswerPart(target, 2, at), values[use.Text!], into);
        }

        CoreExpression server = TestNumber(target, BuiltInTypes.TestServer, at);
        if (ReferenceEquals(use.Function, WebTestFunctions.Pretend))
        {
            return new CorePrimitive(CoreOperation.WebTestPretend, [server, WebText(use.Site!, at), values[use.Text!]], CoreType.Nothing, at);
        }

        bool signed = ReferenceEquals(use.Function, WebTestFunctions.Visitor);
        CoreExpression fresh = use.Fresh is { } written ? values[written] : new CoreConstant(CoreType.Bool, false, at);
        CoreExpression number = new CorePrimitive(
            CoreOperation.WebTestVisitor,
            [server, use.Email is { } email ? values[email] : WebText(string.Empty, at), WebText(string.Join('\n', use.Roles), at), new CoreConstant(CoreType.Bool, signed, at), fresh],
            CoreType.IntType,
            at);
        return new CoreConstruct(Names.TypeOf(BuiltInTypes.TestVisitor), BuiltInTypes.TestVisitorName, [Hold(number, at, into)], at);
    }

    private CoreRead LowerAwaitedWebTest(SyntaxNode expression, SyntaxNode call, WebTestUse use, List<CoreStatement> into)
    {
        TextSpan at = call.Span;
        if (WebTestFunctions.IsServer(use.Function))
        {
            CoreExpression[] settings = use.Settings is { } given ? [LowerValue(given, into)] : [];
            CoreLocal started = Temporary(CoreType.IntType, at);
            into.Add(Set(started, new CoreAwait(new CorePrimitive(CoreOperation.WebTestServer, settings, CoreType.IntType, at), expression.Span), at));
            return Hold(new CoreConstruct(Names.TypeOf(BuiltInTypes.TestServer), BuiltInTypes.TestServerName, [new CoreRead(started, at)], at), at, into);
        }

        Dictionary<SyntaxNode, CoreExpression> values = LowerInOrder([.. new[] { use.Target, use.Link, use.Body }.OfType<SyntaxNode>()], into);
        CoreRead visitor = Hold(TestNumber(values[use.Target!], BuiltInTypes.TestVisitor, at), at, into);
        CoreExpression address = use.Link is { } link ? values[link] : WebText(use.Address!, at);
        CoreExpression kind = WebText(use.Body is null ? CoreWebTests.NoBody : use.SendsForm ? CoreWebTests.FormBody : CoreWebTests.JsonBody, at);
        CoreExpression body = use.Body is { } sent ? values[sent] : WebText(string.Empty, at);
        if (use is { Body: { } node, BodyType: { } type })
        {
            address = Hold(address, at, into);
            CoreRead json = Hold(new CoreCall(_lifted.Json.To(type), [body], Names.TypeOf(BuiltInTypes.ResultOf(AgniType.Text, BuiltInTypes.JsonError)), node.Span), node.Span, into);
            CoreLocal text = Temporary(CoreType.Text, at);
            CoreLocal shape = Temporary(CoreType.Text, at);
            into.Add(new CoreIf(
                new CoreIsCase(json, BuiltInTypes.Ok, at),
                [Set(text, new CoreGetField(json, BuiltInTypes.Ok, 0, CoreType.Text, at), at), Set(shape, kind, at)],
                [Set(text, WebText(string.Empty, at), at), Set(shape, WebText(CoreWebTests.UnwrittenBody, at), at)],
                at));
            body = new CoreRead(text, at);
            kind = new CoreRead(shape, at);
        }

        CoreLocal answer = Temporary(CoreType.Text, at);
        into.Add(Set(answer, new CoreAwait(new CorePrimitive(CoreOperation.WebTestSend, [visitor, WebText(use.Method, at), address, kind, body], CoreType.Text, at), expression.Span), at));
        CorePrimitive Part(CoreOperation operation, CoreType partType) => new(operation, [new CoreRead(answer, at)], partType, at);
        return Hold(
            new CoreConstruct(
                Names.TypeOf(BuiltInTypes.TestAnswer),
                BuiltInTypes.TestAnswerName,
                [Part(CoreOperation.WebTestStatus, CoreType.IntType), Part(CoreOperation.WebTestText, CoreType.Text), Part(CoreOperation.WebTestHeaders, CoreType.Text)],
                at),
            at,
            into);
    }

    private CoreCall ReadTestAnswer(SyntaxNode call, AgniType wanted, CoreExpression text) =>
        new(
            _lifted.Json.From(wanted),
            [text, new CoreConstant(CoreType.IntType, JsonTypes.UsualMost, call.Span), new CoreConstant(CoreType.Bool, false, call.Span)],
            Names.TypeOf(BuiltInTypes.ResultOf(wanted, BuiltInTypes.JsonError)),
            call.Span);

    private CoreRead LowerTestHeader(SyntaxNode call, CoreExpression headers, CoreExpression name, List<CoreStatement> into)
    {
        TextSpan at = call.Span;
        CoreType result = Names.TypeOf(BuiltInTypes.OptionOf(AgniType.Text));
        CoreRead found = Hold(new CorePrimitive(CoreOperation.WebTestHeader, [headers, name], CoreType.Text, at), at, into);
        CoreLocal given = Temporary(result, at);
        into.Add(new CoreIf(
            new CorePrimitive(CoreOperation.Equal, [new CorePrimitive(CoreOperation.WebAnswerKind, [found], CoreType.IntType, at), new CoreConstant(CoreType.IntType, CallAnswer.Answered, at)], CoreType.Bool, at),
            [Set(given, new CoreConstruct(result, BuiltInTypes.Some, [new CorePrimitive(CoreOperation.WebAnswerBody, [found], CoreType.Text, at)], at), at)],
            [Set(given, new CoreConstruct(result, BuiltInTypes.None, [], at), at)],
            at));
        return new CoreRead(given, at);
    }

    private static CoreGetField TestAnswerPart(CoreExpression answer, int index, TextSpan at) =>
        new(answer, BuiltInTypes.TestAnswerName, index, index == 0 ? CoreType.IntType : CoreType.Text, at);

    private static CoreGetField TestNumber(CoreExpression value, AgniType type, TextSpan at) => new(value, type.Name, 0, CoreType.IntType, at);
}
