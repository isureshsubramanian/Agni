using Agni.Core;
using Agni.Diagnostics;
using Agni.Tests.Functions;

namespace Agni.Tests.DatabaseGroup;

internal static class DatabaseProofKit
{
    public const string Stand =
        "fn stored() -> Int {\n    return 1\n}\n\n"
        + "fn changed() -> Int {\n    return 1\n}\n\n"
        + "fn changed_many() -> Int {\n    return 1\n}\n\n"
        + "fn change_failed() -> Bool {\n    return false\n}\n\n"
        + "fn is_none() -> Bool {\n    return false\n}\n\n"
        + "fn rows(most: Int) -> List<Int> {\n    return [most]\n}\n\n"
        + "fn all_rows() -> List<Int> {\n    return [1]\n}\n\n"
        + "fn row_count(most: Int) -> Int {\n    return most\n}\n\n"
        + "fn stored_text() -> Text {\n    return \"a\"\n}\n\n";

    private static readonly string[] Names = ["stored", "changed", "changed_many", "change_failed", "is_none", "rows", "all_rows", "row_count", "stored_text"];

    public static CoreProgram Program(string source)
    {
        CoreProgram program = CoreKit.Lower(Stand + source, "database.agni");
        return program with
        {
            Functions = [.. program.Functions.Where(static f => !Names.Contains(f.Name)).Select(Changed)],
            Tests = [.. program.Tests.Select(Changed)],
        };
    }

    public static CoreProgram WithDatabaseParameter(CoreProgram program, string function) => program with
    {
        Functions = [.. program.Functions.Select(f => string.Equals(f.Name, function, StringComparison.Ordinal)
            ? f with { Parameters = [.. f.Parameters.Select(static (p, i) => i == 0 ? p with { Type = CoreType.Handle("Database") } : p)] }
            : f)],
    };

    private static CoreFunction Changed(CoreFunction function)
    {
        var builder = new Builder(function);
        IReadOnlyList<CoreStatement> body = builder.Statements(function.Body);
        return function with { Body = body, Locals = [.. function.Locals, .. builder.Added] };
    }

    private sealed class Builder(CoreFunction function)
    {
        private int next = function.Parameters.Concat(function.Locals).Select(static l => l.Index).DefaultIfEmpty(-1).Max() + 1;

        private int loop = 1000;

        public List<CoreLocal> Added { get; } = [];

        public IReadOnlyList<CoreStatement> Statements(IReadOnlyList<CoreStatement> statements) => [.. statements.SelectMany(One)];

        private IEnumerable<CoreStatement> One(CoreStatement statement)
        {
            var into = new List<CoreStatement>();
            CoreStatement changed = statement switch
            {
                CoreSet set => set with { Value = Value(set.Value, into) },
                CoreDo action => action with { Value = Value(action.Value, into) },
                CoreIf choice => choice with { Condition = Value(choice.Condition, into), Then = Statements(choice.Then), Else = Statements(choice.Else) },
                CoreLoop repeated => repeated with { Before = Statements(repeated.Before), Body = Statements(repeated.Body), Next = Statements(repeated.Next) },
                CoreCheck check => check with { Condition = Value(check.Condition, into) },
                CoreJump { Value: { } given } jump => jump with { Value = Value(given, into) },
                _ => statement,
            };
            return [.. into, changed];
        }

        private CoreExpression Value(CoreExpression expression, List<CoreStatement> into) => expression switch
        {
            CorePrimitive primitive => primitive with { Arguments = [.. primitive.Arguments.Select(a => Value(a, into))] },
            CoreCall call when Names.Contains(call.Function) => Stored(call, into),
            CoreCall call => call with { Arguments = [.. call.Arguments.Select(a => Value(a, into))] },
            CoreConstruct made => made with { Fields = [.. made.Fields.Select(a => Value(a, into))] },
            CoreGetField field => field with { Value = Value(field.Value, into) },
            CoreIsCase asked => asked with { Value = Value(asked.Value, into) },
            _ => expression,
        };

        private CoreExpression Stored(CoreCall call, List<CoreStatement> into)
        {
            TextSpan at = call.Span;
            CoreExpression database = Part(CoreHandlePart.Opened, CoreType.Handle("Database"), at,
                new CoreHandleCall(CoreHandleAction.Open, null, null, null, null, CoreType.LibraryOpening, at));
            CoreExpression limited = Part(CoreHandlePart.Choose, CoreType.Handle("Database"), at, Part(CoreHandlePart.Choose, CoreType.Handle("Database"), at, database, Given(new CoreConstant(CoreType.Text, "u", at))), Given(Number(5, at)));
            CoreExpression Given(CoreExpression value) => Part(CoreHandlePart.AddValue, CoreType.LibraryValues, at, Part(CoreHandlePart.NewValues, CoreType.LibraryValues, at), value);
            CoreExpression Answer(CoreExpression? most = null, bool rows = true) =>
                new CoreHandleCall(CoreHandleAction.Ask, null, limited, Part(CoreHandlePart.NewValues, CoreType.LibraryValues, at), most, CoreType.LibraryAnswer, at) { GivesRows = rows };
            CoreExpression most = call.Arguments.Count == 0 ? Number(1, at) : Value(call.Arguments[0], into);
            return call.Function switch
            {
                "stored" => Part(CoreHandlePart.Value, CoreType.IntType, at, Answer(most), Number(0, at), Number(0, at)),
                "stored_text" => Part(CoreHandlePart.Value, CoreType.Text, at, Answer(most), Number(0, at), Number(0, at)),
                "changed" => Part(CoreHandlePart.Changed, CoreType.IntType, at, Answer(rows: false)),
                "changed_many" => Part(CoreHandlePart.Changed, CoreType.IntType, at, Answer(rows: false)),
                "change_failed" => Part(CoreHandlePart.Failed, CoreType.Bool, at, new CoreHandleCall(CoreHandleAction.Save, null, limited, null, null, CoreType.LibraryAnswer, at)),
                "is_none" => Part(CoreHandlePart.IsNone, CoreType.Bool, at, Answer(most), Number(0, at), Number(0, at)),
                "row_count" => Part(CoreHandlePart.Count, CoreType.IntType, at, Answer(most)),
                "rows" => Rows(Answer(most), call.Type, into),
                _ => Rows(Answer(), call.Type, into),
            };
        }

        private CoreRead Rows(CoreExpression answer, CoreType list, List<CoreStatement> into)
        {
            TextSpan at = answer.Span;
            CoreLocal kept = Local(CoreType.LibraryAnswer, at);
            CoreLocal found = Local(list, at);
            CoreLocal index = Local(CoreType.IntType, at);
            CoreLocal end = Local(CoreType.IntType, at);
            into.Add(new CoreSet(kept, answer, at));
            into.Add(new CoreSet(found, new CorePrimitive(CoreOperation.ListMake, [], list, at), at));
            into.Add(new CoreSet(index, Number(0, at), at));
            into.Add(new CoreSet(end, Part(CoreHandlePart.Count, CoreType.IntType, at, new CoreRead(kept, at)), at));
            CoreExpression row = Part(CoreHandlePart.Value, CoreType.IntType, at, new CoreRead(kept, at), new CoreRead(index, at), Number(0, at));
            into.Add(new CoreLoop(
                loop++,
                [],
                new CorePrimitive(CoreOperation.Less, [new CoreRead(index, at), new CoreRead(end, at)], CoreType.Bool, at),
                [new CoreSet(found, new CorePrimitive(CoreOperation.ListPush, [new CoreRead(found, at), row], list, at), at)],
                [new CoreSet(index, new CorePrimitive(CoreOperation.AddInt, [new CoreRead(index, at), Number(1, at)], CoreType.IntType, at) { IsLoopIncrement = true }, at)],
                at)
            {
                Counter = new CoreLoopCounter(index, end),
            });
            return new CoreRead(found, at);
        }

        private CoreLocal Local(CoreType type, TextSpan at)
        {
            var made = new CoreLocal(next, "$db" + next, type, CoreLocalKind.Temporary, at);
            next++;
            Added.Add(made);
            return made;
        }

        private static CoreConstant Number(long value, TextSpan at) => new(CoreType.IntType, value, at);

        private static CoreHandleValue Part(CoreHandlePart part, CoreType type, TextSpan at, params CoreExpression[] arguments) => new(part, arguments, type, at);
    }
}
