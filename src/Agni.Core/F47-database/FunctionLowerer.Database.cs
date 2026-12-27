using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreDatabaseValue LowerDatabaseChoice(SyntaxNode node, DatabaseCall call, List<CoreStatement> into)
    {
        CoreDatabasePart part = call.Kind switch
        {
            DatabaseCallKind.ForUser => CoreDatabasePart.ForUser,
            DatabaseCallKind.WithLimit => CoreDatabasePart.WithLimit,
            _ => throw Unexpected(node, "asks the database without 'await'"),
        };
        CoreExpression database = Kept(DatabaseOf(node, call), into);
        return new CoreDatabaseValue(part, [database, LowerValue(call.Values.Single(), into)], CoreType.Database, node.Span);
    }

    private CoreRead LowerDatabaseCall(SyntaxNode expression, SyntaxNode node, DatabaseCall call, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        AgniType result = _file.TypeOf(node) is { IsError: false } known ? known : _file.TypeOf(expression);
        if (result.Kind != TypeKind.Result)
        {
            throw Unexpected(node, "is a database call without a result type");
        }

        if (call.Kind == DatabaseCallKind.Open)
        {
            CoreRead opening = WaitFor(new CoreDatabaseCall(CoreDatabaseAction.Open, null, null, null, null, CoreType.DatabaseOpening, at) { Package = call.Package }, expression.Span, into);
            return Answered(result, opening, [], Part(CoreDatabasePart.Opened, Names.TypeOf(result.Element!), at, opening), at, into);
        }

        if (call.Kind == DatabaseCallKind.Named)
        {
            return LowerNamedCall(expression, node, call, result, into);
        }

        CoreDatabaseAction action = call.Kind switch
        {
            DatabaseCallKind.Read or DatabaseCallKind.ReadOne => CoreDatabaseAction.Read,
            DatabaseCallKind.Change => CoreDatabaseAction.Change,
            DatabaseCallKind.ChangeRead => CoreDatabaseAction.ChangeRead,
            DatabaseCallKind.ChangeMany => CoreDatabaseAction.ChangeMany,
            _ => throw Unexpected(node, "does not wait, so it takes no 'await'"),
        };
        CoreExpression database = Kept(DatabaseOf(node, call), into);
        if (call.Kind == DatabaseCallKind.ChangeRead && _transaction is null && HasRowRules(node, call))
        {
            return LowerCheckedChange(expression, node, call, result, database, into);
        }

        return LowerCommand(expression, node, call, action, result, database, into);
    }

    private CoreRead LowerNamedCall(SyntaxNode expression, SyntaxNode node, DatabaseCall call, AgniType result, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        CoreExpression handle = Kept(DatabaseOf(node, call), into);
        CoreRead values = NewValues(at, into);
        foreach (SyntaxNode value in call.Values)
        {
            AddValue(value, values, into);
        }

        CoreRead answer = WaitFor(
            new CoreDatabaseCall(CoreDatabaseAction.Named, null, handle, values, null, CoreType.DatabaseAnswer, at) { Package = call.Package, Function = call.Function },
            expression.Span,
            into);
        var first = new CoreConstant(CoreType.IntType, 0L, at);
        return Answered(result, answer, [], Part(CoreDatabasePart.Value, Names.TypeOf(result.Element!), at, answer, first, first), at, into);
    }

    private CoreRead LowerCommand(SyntaxNode expression, SyntaxNode node, DatabaseCall call, CoreDatabaseAction action, AgniType result, CoreExpression database, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        CoreRead values;
        CoreExpression most;
        if (action == CoreDatabaseAction.ChangeMany)
        {
            CoreExpression items = Kept(call.Values.Single(), into);
            most = MostOf(node, call, into);
            values = NewValues(at, into);
            AddRows(node, call, items, values, into);
        }
        else
        {
            values = NewValues(at, into);
            foreach (SyntaxNode value in call.Values)
            {
                AddValue(value, values, into);
            }

            most = call.Kind == DatabaseCallKind.ReadOne ? new CoreConstant(CoreType.IntType, 1L, at) : MostOf(node, call, into);
        }

        SqlCommandText command = call.Command ?? throw Unexpected(node, "has no command");
        CoreRead answer = WaitFor(
            new CoreDatabaseCall(action, command, database, values, most, CoreType.DatabaseAnswer, at) { Fields = FieldsOf(call) },
            expression.Span,
            into);
        return action is CoreDatabaseAction.Read or CoreDatabaseAction.ChangeRead
            ? LowerRows(node, call, result, answer, database, into)
            : Answered(result, answer, [], Part(CoreDatabasePart.Changed, CoreType.IntType, at, answer), at, into);
    }

    private static bool HasRowRules(SyntaxNode node, DatabaseCall call) =>
        call.Row?.Data?.Cases is [var made]
            ? made.Fields.Any(static field => (field.Type.Kind == TypeKind.Option ? field.Type.Element! : field.Type).Range is not null)
            : throw Unexpected(node, "has rows that are not a record");

    private CoreRead LowerCheckedChange(SyntaxNode expression, SyntaxNode node, DatabaseCall call, AgniType resultType, CoreExpression database, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        CoreLocal given = Temporary(Names.TypeOf(resultType), at);
        CoreRead opening = WaitFor(new CoreDatabaseCall(CoreDatabaseAction.Begin, null, database, null, null, CoreType.DatabaseOpening, at), expression.Span, into);
        var steps = new List<CoreStatement>();
        CoreRead inside = Hold(Part(CoreDatabasePart.Opened, CoreType.Database, at, opening), at, steps);
        CoreRead rows = LowerCommand(expression, node, call, CoreDatabaseAction.ChangeRead, resultType, inside, steps);
        steps.Add(Set(given, rows, at));
        var save = new List<CoreStatement>();
        CoreRead saved = WaitFor(new CoreDatabaseCall(CoreDatabaseAction.Save, null, inside, null, null, CoreType.DatabaseAnswer, at), expression.Span, save);
        FinishAnswer(given, saved, [], at, save);
        steps.Add(new CoreIf(
            new CoreIsCase(new CoreRead(given, at), BuiltInTypes.Ok, at),
            save,
            [new CoreDo(new CoreAwait(new CoreDatabaseCall(CoreDatabaseAction.Undo, null, inside, null, null, CoreType.DatabaseAnswer, at), expression.Span), at)],
            at));
        FinishAnswer(given, opening, steps, at, into);
        return new CoreRead(given, at);
    }

    private static SyntaxNode DatabaseOf(SyntaxNode node, DatabaseCall call) => call.Database ?? throw Unexpected(node, "names no database");

    private CoreExpression MostOf(SyntaxNode node, DatabaseCall call, List<CoreStatement> into) =>
        Kept(call.Most ?? throw Unexpected(node, "has no 'most:'"), into);

    private CoreExpression Kept(SyntaxNode node, List<CoreStatement> into)
    {
        CoreExpression value = LowerValue(node, into);
        return value is CoreConstant ? value : Hold(value, node.Span, into);
    }

    private CoreRead WaitFor(CoreDatabaseCall call, TextSpan span, List<CoreStatement> into)
    {
        CoreLocal answer = Temporary(call.Type, span);
        into.Add(Set(answer, new CoreAwait(call, span), span));
        return new CoreRead(answer, span);
    }

    private static CoreDatabaseValue Part(CoreDatabasePart part, CoreType type, TextSpan at, params CoreExpression[] arguments) =>
        new(part, arguments, type, at);

    private static CoreConstruct DatabaseFailed(CoreType result, CoreExpression kind, CoreExpression message, TextSpan at) =>
        new(result, BuiltInTypes.Err, [new CoreConstruct(result.Arguments[1], result.Arguments[1].Name, [kind, message], at)], at);

    private CoreRead Answered(AgniType type, CoreRead answer, List<CoreStatement> steps, CoreExpression value, TextSpan at, List<CoreStatement> into)
    {
        CoreType result = Names.TypeOf(type);
        CoreLocal given = Temporary(result, at);
        steps.Add(Set(given, new CoreConstruct(result, BuiltInTypes.Ok, [value], at), at));
        FinishAnswer(given, answer, steps, at, into);
        return new CoreRead(given, at);
    }

    private static void FinishAnswer(CoreLocal given, CoreRead answer, List<CoreStatement> steps, TextSpan at, List<CoreStatement> into) =>
        into.Add(new CoreIf(
            Part(CoreDatabasePart.Failed, CoreType.Bool, at, answer),
            [Set(given, DatabaseFailed(given.Type, Part(CoreDatabasePart.FailureKind, CoreType.Text, at, answer), Part(CoreDatabasePart.FailureMessage, CoreType.Text, at, answer), at), at)],
            steps,
            at));

    private CoreRead NewValues(TextSpan at, List<CoreStatement> into)
    {
        CoreLocal values = Temporary(CoreType.DatabaseValues, at);
        into.Add(Set(values, Part(CoreDatabasePart.NewValues, CoreType.DatabaseValues, at), at));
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
                into.Add(new CoreDo(Part(CoreDatabasePart.AddList, CoreType.DatabaseValues, at, values, value), at));
                break;
            case CoreTypeKind.Choice when CoreBuiltInData.IsOption(value.Type) && value.Type.Arguments[0].Kind is CoreTypeKind.IntType or CoreTypeKind.FloatType or CoreTypeKind.Bool or CoreTypeKind.Text:
                into.Add(new CoreIf(
                    new CoreIsCase(value, BuiltInTypes.None, at),
                    [AddTo(values, at)],
                    [AddTo(values, at, new CoreGetField(value, BuiltInTypes.Some, 0, value.Type.Arguments[0], at))],
                    at));
                break;
            default:
                throw Unexpected(node, $"has the type {value.Type}, which a database value cannot have");
        }
    }

    private static CoreDo AddTo(CoreRead values, TextSpan at, params CoreExpression[] value) =>
        new(Part(CoreDatabasePart.AddValue, CoreType.DatabaseValues, at, [values, .. value]), at);

    private void AddRows(SyntaxNode node, DatabaseCall call, CoreExpression items, CoreRead values, List<CoreStatement> into)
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

        body.Add(new CoreDo(Part(CoreDatabasePart.EndRow, CoreType.DatabaseValues, at, values), at));
        into.Add(CountedLoop(index, count, body, at));
    }

    private CoreRead LowerRows(SyntaxNode node, DatabaseCall call, AgniType resultType, CoreRead answer, CoreExpression database, List<CoreStatement> into)
    {
        TextSpan at = node.Span;
        (CoreType row, CaseSymbol made) = RowOf(node, call);
        bool single = call.Kind == DatabaseCallKind.ReadOne;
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
            Set(count, Part(CoreDatabasePart.Count, CoreType.IntType, at, answer), at),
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
                .. _transaction is null
                    ? Array.Empty<CoreStatement>()
                    : [new CoreDo(Part(CoreDatabasePart.Fail, CoreType.Database, at, database, new CoreConstant(CoreType.Text, CoreDatabaseNames.BadRow, at), new CoreRead(problem, at)), at)],
                Set(given, DatabaseFailed(result, new CoreConstant(CoreType.Text, CoreDatabaseNames.BadRow, at), new CoreRead(problem, at), at), at),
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
        steps.Add(Set(value, Part(CoreDatabasePart.Value, type, at, spot), at));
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
            Part(CoreDatabasePart.IsNone, CoreType.Bool, at, spot),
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

    private (CoreType Type, CaseSymbol Made) RowOf(SyntaxNode node, DatabaseCall call) =>
        call.Row is { Kind: TypeKind.Record, Data.Cases: [var made] } row
            ? (Names.TypeOf(row), made)
            : throw Unexpected(node, "has rows that are not a record");

    private IReadOnlyList<DatabaseField> FieldsOf(DatabaseCall call) =>
        call.Row?.Data?.Cases is [var made]
            ? [.. made.Fields.Select(field => field.Type.Kind == TypeKind.Option
                ? new DatabaseField(field.Name, Names.TypeOf(field.Type.Element!).Name + "?")
                : new DatabaseField(field.Name, Names.TypeOf(field.Type).Name))]
            : [];

    private sealed record RowPlace(CoreRead Answer, CoreLocal Index, CoreLocal Problem, int Loop, TextSpan At);
}
