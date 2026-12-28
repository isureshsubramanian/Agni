using Agni.CheckedText;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreHandleValue LowerHandleChoice(SyntaxNode node, HandleCall call, List<CoreStatement> into)
    {
        if (call.Function is not { Waits: false } function)
        {
            throw Unexpected(node, "asks a library without 'await'");
        }

        CoreExpression handle = Kept(HandleOf(node, call), into);
        CoreRead values = NewValues(node.Span, into);
        AddValues(call, values, into);
        return Part(CoreHandlePart.Choose, handle.Type, node.Span, handle, values) with { Function = function.Name };
    }

    private CoreRead LowerHandleCall(SyntaxNode expression, SyntaxNode node, HandleCall call, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        AgniType result = _file.TypeOf(node) is { IsError: false } known ? known : _file.TypeOf(expression);
        if (result.Kind != TypeKind.Result)
        {
            throw Unexpected(node, "is a library call without a result type");
        }

        if (call.Function is not { } function)
        {
            CoreRead opening = WaitFor(new CoreHandleCall(CoreHandleAction.Open, null, null, null, null, CoreType.LibraryOpening, at) {
                Package = call.RuntimePackage,
                UsesOpeningSettings = call.Library.Declaration.Section is not null,
            }, expression.Span, into);
            return Answered(result, opening, [], Part(CoreHandlePart.Opened, Names.TypeOf(result.Element!), at, opening), at, into);
        }

        if (!function.Waits)
        {
            throw Unexpected(node, "does not wait, so it takes no 'await'");
        }

        CoreExpression handle = Kept(HandleOf(node, call), into);
        return function is { Changes: true, GivesRows: true } && _block is null && HasRowRules(node, call)
            ? LowerCheckedChange(expression, node, call, result, handle, into)
            : LowerQuestion(expression, node, call, function, result, handle, into);
    }

    private CoreRead LowerQuestion(SyntaxNode expression, SyntaxNode node, HandleCall call, HandleFunction function, AgniType result, CoreExpression handle, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        CoreRead values;
        CoreExpression? most;
        if (function.Many)
        {
            CoreExpression items = Kept(call.Values.Single(), into);
            most = MostOf(node, call, function, into);
            values = NewValues(at, into);
            AddRows(node, call, items, values, into);
        }
        else
        {
            values = NewValues(at, into);
            AddValues(call, values, into);
            most = MostOf(node, call, function, into);
        }

        if (function.TakesText && call.Command is null)
        {
            throw Unexpected(node, "has no command");
        }

        CoreRead answer = WaitFor(
            new CoreHandleCall(CoreHandleAction.Ask, call.Command, handle, values, most, CoreType.LibraryAnswer, at)
            {
                Package = call.RuntimePackage,
                Function = function.Name,
                GivesRows = function.GivesRows,
                Fields = FieldsOf(call),
            },
            expression.Span,
            into);
        if (function.GivesRows)
        {
            return LowerRows(node, call, result, answer, handle, into);
        }

        var first = new CoreConstant(CoreType.IntType, 0L, at);
        if (function.Answer == HandleAnswer.OptionalText)
        {
            CoreType option = Names.TypeOf(result.Element!);
            CoreLocal optional = Temporary(option, at);
            var read = new CoreIf(
                Part(CoreHandlePart.IsNone, CoreType.Bool, at, answer, first, first),
                [Set(optional, new CoreConstruct(option, BuiltInTypes.None, [], at), at)],
                [Set(optional, new CoreConstruct(option, BuiltInTypes.Some, [Part(CoreHandlePart.Value, CoreType.Text, at, answer, first, first)], at), at)],
                at);
            return Answered(result, answer, [read], new CoreRead(optional, at), at, into);
        }

        CoreExpression? value = function.Answer switch
        {
            HandleAnswer.Empty => null,
            HandleAnswer.Count => Part(CoreHandlePart.Changed, CoreType.IntType, at, answer),
            _ => Part(CoreHandlePart.Value, Names.TypeOf(result.Element!), at, answer, first, first),
        };
        return Answered(result, answer, [], value, at, into);
    }

    private static bool HasRowRules(SyntaxNode node, HandleCall call) =>
        call.Row?.Data?.Cases is [var made]
            ? made.Fields.Any(static field => (field.Type.Kind == TypeKind.Option ? field.Type.Element! : field.Type).Range is not null)
            : throw Unexpected(node, "has rows that are not a record");

    private CoreRead LowerCheckedChange(SyntaxNode expression, SyntaxNode node, HandleCall call, AgniType resultType, CoreExpression handle, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        CoreLocal given = Temporary(Names.TypeOf(resultType), at);
        CoreRead opening = WaitFor(new CoreHandleCall(CoreHandleAction.Begin, null, handle, null, null, CoreType.LibraryOpening, at), expression.Span, into);
        var steps = new List<CoreStatement>();
        CoreRead inside = Hold(Part(CoreHandlePart.Opened, handle.Type, at, opening), at, steps);
        CoreRead rows = LowerQuestion(expression, node, call, call.Function!, resultType, inside, steps);
        steps.Add(Set(given, rows, at));
        var save = new List<CoreStatement>();
        CoreRead saved = WaitFor(new CoreHandleCall(CoreHandleAction.Save, null, inside, null, null, CoreType.LibraryAnswer, at), expression.Span, save);
        FinishAnswer(given, saved, [], at, save);
        steps.Add(new CoreIf(
            new CoreIsCase(new CoreRead(given, at), BuiltInTypes.Ok, at),
            save,
            [new CoreDo(new CoreAwait(new CoreHandleCall(CoreHandleAction.Undo, null, inside, null, null, CoreType.LibraryAnswer, at), expression.Span), at)],
            at));
        FinishAnswer(given, opening, steps, at, into);
        return new CoreRead(given, at);
    }

    private static SyntaxNode HandleOf(SyntaxNode node, HandleCall call) => call.Handle ?? throw Unexpected(node, "names no library handle");

    private CoreExpression? MostOf(SyntaxNode node, HandleCall call, HandleFunction function, List<CoreStatement> into) =>
        function.HasMost ? Kept(call.Most ?? throw Unexpected(node, "has no 'most:'"), into)
        : function.Answer == HandleAnswer.Row ? new CoreConstant(CoreType.IntType, 1L, node.Span)
        : null;

    private void AddValues(HandleCall call, CoreRead values, List<CoreStatement> into)
    {
        foreach (SyntaxNode value in call.Values)
        {
            AddValue(value, values, into);
        }
    }

    private CoreExpression Kept(SyntaxNode node, List<CoreStatement> into)
    {
        CoreExpression value = LowerValue(node, into);
        return value is CoreConstant ? value : Hold(value, node.Span, into);
    }

    private CoreRead WaitFor(CoreHandleCall call, TextSpan span, List<CoreStatement> into)
    {
        CoreLocal answer = Temporary(call.Type, span);
        into.Add(Set(answer, new CoreAwait(call, span), span));
        return new CoreRead(answer, span);
    }

    private static CoreHandleValue Part(CoreHandlePart part, CoreType type, TextSpan at, params CoreExpression[] arguments) =>
        new(part, arguments, type, at);

    private static CoreConstruct CallFailed(CoreType result, CoreExpression kind, CoreExpression message, TextSpan at)
    {
        CoreType error = result.Arguments[1];
        string caseName = error.Name[(error.Name.LastIndexOf('$') + 1)..];
        return new CoreConstruct(result, BuiltInTypes.Err, [new CoreConstruct(error, caseName, [kind, message], at)], at);
    }

    private CoreRead Answered(AgniType type, CoreRead answer, List<CoreStatement> steps, CoreExpression? value, TextSpan at, List<CoreStatement> into)
    {
        CoreType result = Names.TypeOf(type);
        CoreLocal given = Temporary(result, at);
        steps.Add(Set(given, new CoreConstruct(result, BuiltInTypes.Ok, value is null ? [] : [value], at), at));
        FinishAnswer(given, answer, steps, at, into);
        return new CoreRead(given, at);
    }

    private static void FinishAnswer(CoreLocal given, CoreRead answer, List<CoreStatement> steps, TextSpan at, List<CoreStatement> into) =>
        into.Add(new CoreIf(
            Part(CoreHandlePart.Failed, CoreType.Bool, at, answer),
            [Set(given, CallFailed(given.Type, Part(CoreHandlePart.FailureKind, CoreType.Text, at, answer), Part(CoreHandlePart.FailureMessage, CoreType.Text, at, answer), at), at)],
            steps,
            at));

    private CoreRead NewValues(TextSpan at, List<CoreStatement> into)
    {
        CoreLocal values = Temporary(CoreType.LibraryValues, at);
        into.Add(Set(values, Part(CoreHandlePart.NewValues, CoreType.LibraryValues, at), at));
        return new CoreRead(values, at);
    }

    private void AddValue(SyntaxNode node, CoreRead values, List<CoreStatement> into)
    {
        CoreExpression value = LowerValue(node, into);
        AddValue(value.Type.Kind == CoreTypeKind.Choice ? Hold(value, node.Span, into) : value, node, values, into);
    }

    private static void AddValue(CoreExpression value, SyntaxNode node, CoreRead values, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        switch (value.Type.Kind)
        {
            case CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text:
                into.Add(AddTo(values, at, value));
                break;
            case CoreTypeKind.List when value.Type.Arguments[0].Kind is CoreTypeKind.IntType or CoreTypeKind.Text:
                into.Add(new CoreDo(Part(CoreHandlePart.AddList, CoreType.LibraryValues, at, values, value), at));
                break;
            case CoreTypeKind.Choice when CoreBuiltInData.IsOption(value.Type) && value.Type.Arguments[0].Kind is CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text:
                into.Add(new CoreIf(
                    new CoreIsCase(value, BuiltInTypes.None, at),
                    [AddTo(values, at)],
                    [AddTo(values, at, new CoreGetField(value, BuiltInTypes.Some, 0, value.Type.Arguments[0], at))],
                    at));
                break;
            default:
                throw Unexpected(node, $"has the type {value.Type}, which a value for a library cannot have");
        }
    }

    private static CoreDo AddTo(CoreRead values, TextSpan at, params CoreExpression[] value) =>
        new(Part(CoreHandlePart.AddValue, CoreType.LibraryValues, at, [values, .. value]), at);

    private void AddRows(SyntaxNode node, HandleCall call, CoreExpression items, CoreRead values, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        (CoreType row, CaseSymbol made) = RowOf(node, call);
        CoreLocal index = Temporary(CoreType.IntType, at);
        CoreLocal count = Temporary(CoreType.IntType, at);
        CoreLocal item = Temporary(row, at);
        into.Add(Set(index, new CoreConstant(CoreType.IntType, 0L, at), at));
        into.Add(Set(count, new CorePrimitive(CoreOperation.ListLength, [items], CoreType.IntType, at), at));
        var body = new List<CoreStatement>
        {
            Set(item, new CorePrimitive(CoreOperation.ListGet, [items, new CoreRead(index, at)], row, at), at),
        };
        for (int i = 0; i < made.Fields.Count; i++)
        {
            AddValue(new CoreGetField(new CoreRead(item, at), made.Name, i, Names.TypeOf(made.Fields[i].Type), at), node, values, body);
        }

        body.Add(new CoreDo(Part(CoreHandlePart.EndRow, CoreType.LibraryValues, at, values), at));
        into.Add(CountedLoop(index, count, body, at));
    }

    private CoreRead LowerRows(SyntaxNode node, HandleCall call, AgniType resultType, CoreRead answer, CoreExpression handle, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        (CoreType row, CaseSymbol made) = RowOf(node, call);
        bool single = call.Function?.Answer == HandleAnswer.Row;
        CoreType kept = Names.TypeOf(resultType.Element!);
        CoreLocal rows = Temporary(kept, at);
        CoreLocal index = Temporary(CoreType.IntType, at);
        CoreLocal count = Temporary(CoreType.IntType, at);
        CoreLocal problem = Temporary(CoreType.Text, at);
        var steps = new List<CoreStatement>
        {
            Set(rows, single ? new CoreConstruct(kept, BuiltInTypes.None, [], at) : new CorePrimitive(CoreOperation.ListMake, [], kept, at), at),
            Set(problem, new CoreConstant(CoreType.Text, string.Empty, at), at),
            Set(index, new CoreConstant(CoreType.IntType, 0L, at), at),
            Set(count, Part(CoreHandlePart.Count, CoreType.IntType, at, answer), at),
        };
        var place = new RowPlace(answer, index, problem, _nextLoop, at);
        var body = new List<CoreStatement>();
        CoreExpression[] fields = [.. made.Fields.Select((field, i) => ReadField(field, i, place, body))];
        CoreLocal one = Temporary(row, at);
        body.Add(Set(one, new CoreConstruct(row, made.Name, fields, at), at));
        body.Add(Set(
            rows,
            single
                ? new CoreConstruct(kept, BuiltInTypes.Some, [new CoreRead(one, at)], at)
                : new CorePrimitive(CoreOperation.ListPush, [new CoreRead(rows, at), new CoreRead(one, at)], kept, at),
            at));
        steps.Add(CountedLoop(index, count, body, at));

        CoreType result = Names.TypeOf(resultType);
        CoreLocal given = Temporary(result, at);
        steps.Add(new CoreIf(
            new CorePrimitive(CoreOperation.Equal, [new CoreRead(problem, at), new CoreConstant(CoreType.Text, string.Empty, at)], CoreType.Bool, at),
            [Set(given, new CoreConstruct(result, BuiltInTypes.Ok, [new CoreRead(rows, at)], at), at)],
            [
                .. _block is null
                    ? Array.Empty<CoreStatement>()
                    : [new CoreDo(Part(CoreHandlePart.Fail, handle.Type, at, handle, new CoreConstant(CoreType.Text, CoreHandleNames.BadRow, at), new CoreRead(problem, at)), at)],
                Set(given, CallFailed(result, new CoreConstant(CoreType.Text, CoreHandleNames.BadRow, at), new CoreRead(problem, at), at), at),
            ],
            at));
        FinishAnswer(given, answer, steps, at, into);
        return new CoreRead(given, at);
    }

    private CoreRead ReadField(FieldSymbol field, int position, RowPlace place, List<CoreStatement> into)
    {
        TextSpan at = place.At;
        bool optional = field.Type.Kind == TypeKind.Option;
        AgniType written = optional ? field.Type.Element! : field.Type;
        CoreType type = Names.TypeOf(written);
        CoreExpression[] spot = [place.Answer, new CoreRead(place.Index, at), new CoreConstant(CoreType.IntType, (long)position, at)];
        List<CoreStatement> steps = optional ? [] : into;
        CoreLocal value = Temporary(type, at);
        steps.Add(Set(value, Part(CoreHandlePart.Value, type, at, spot), at));
        foreach (RangeTypeSymbol rule in written.Range?.Chain ?? [])
        {
            steps.Add(new CoreIf(
                new CoreCall(Names.Rule(rule), [new CoreRead(value, at)], CoreType.Bool, at),
                [],
                [Set(place.Problem, RowProblem(field, rule, place), at), new CoreJump(CoreJumpKind.Break, place.Loop, null, at)],
                at));
        }

        if (!optional)
        {
            return new CoreRead(value, at);
        }

        CoreType option = Names.TypeOf(field.Type);
        CoreLocal maybe = Temporary(option, at);
        steps.Add(Set(maybe, new CoreConstruct(option, BuiltInTypes.Some, [new CoreRead(value, at)], at), at));
        into.Add(new CoreIf(
            Part(CoreHandlePart.IsNone, CoreType.Bool, at, spot),
            [Set(maybe, new CoreConstruct(option, BuiltInTypes.None, [], at), at)],
            steps,
            at));
        return new CoreRead(maybe, at);
    }

    private static CorePrimitive RowProblem(FieldSymbol field, RangeTypeSymbol rule, RowPlace place)
    {
        TextSpan at = place.At;
        var number = new CorePrimitive(CoreOperation.AddInt, [new CoreRead(place.Index, at), new CoreConstant(CoreType.IntType, 1L, at)], CoreType.IntType, at);
        return new CorePrimitive(
            CoreOperation.Concat,
            [
                new CoreConstant(CoreType.Text, "row ", at),
                new CorePrimitive(CoreOperation.TextOf, [number], CoreType.Text, at),
                new CoreConstant(CoreType.Text, ", column " + field.Name + ": " + rule.FailureText, at),
            ],
            CoreType.Text,
            at);
    }

    private (CoreType Type, CaseSymbol Made) RowOf(SyntaxNode node, HandleCall call) =>
        call.Row is { Kind: TypeKind.Record, Data.Cases: [var made] } row
            ? (Names.TypeOf(row), made)
            : throw Unexpected(node, "has rows that are not a record");

    private IReadOnlyList<HandleField> FieldsOf(HandleCall call) =>
        call.Row?.Data?.Cases is [var made]
            ? [.. made.Fields.Select(field => field.Type.Kind == TypeKind.Option
                ? new HandleField(field.Name, Names.TypeOf(field.Type.Element!).Name + "?")
                : new HandleField(field.Name, Names.TypeOf(field.Type).Name))]
            : [];

    private sealed record RowPlace(CoreRead Answer, CoreLocal Index, CoreLocal Problem, int Loop, TextSpan At);
}
