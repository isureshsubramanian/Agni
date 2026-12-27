using Agni.Core;
using Agni.Database.Checks;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;
using Agni.TestRunner;

namespace Agni.Tests.DatabaseGroup;

internal static class TransactionKit
{
    public static LibrarySettings MayChange { get; } = Database.DatabaseCallKit.SettingsFor(DatabaseEngine.Sqlite);

    public static LibrarySettings MayOnlyRead { get; } = Database.DatabaseCallKit.SettingsFor(DatabaseEngine.Sqlite, changes: false);

    public static CheckedFile CheckWith(string text, LibrarySettings? settings) =>
        Checker.Check(Parser.Parse(new SourceFile("transaction.agni", text)), null, settings);

    public static string Command(string table) => $"sql\"update {table} set v = 1 where v = 2\"";

    public static string Work(params string[] lines) =>
        "async fn work(db: Database) -> Result<Int, DbError> {\n    var total = 0\n"
        + string.Concat(lines.Select(line => "    " + line + "\n")) + "    return Ok(total)\n}\n";

    public static string Draft(params string[] lines) =>
        "use package \"Agni.Drafts\"\n\n" + Work(lines).Replace("db: Database", "d: drafts.Draft", StringComparison.Ordinal).Replace("DbError", "drafts.DraftError", StringComparison.Ordinal);

    public static string LibraryForm(string text) =>
        "use package \"Agni.Database\"\n\n" + text.Replace("await transaction ", "await database.transaction ", StringComparison.Ordinal)
            .Replace("db: Database", "db: database.Database", StringComparison.Ordinal).Replace("DbError", "database.DbError", StringComparison.Ordinal)
            .Replace("open_database()", "database.open()", StringComparison.Ordinal);

    public static string Run(string text, params string[] failures)
    {
        CheckedFile file = CheckWith(text, MayChange);
        Check.True(!file.HasErrors, "the program checks without errors:\n" + DiagnosticText.Format(file.AllDiagnostics));
        CoreProgram program = CoreLowering.Lower(file);
        var machine = new CoreWalker(program, failures);
        return machine.Run("work");
    }

    public static void AllRows(IEnumerable<(string Label, Action Check)> rows, CancellationToken cancellationToken)
    {
        var wrong = new List<string>();
        foreach ((string label, Action check) in rows)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                check();
            }
            catch (CheckFailedException exception)
            {
                wrong.Add($"{label}: {exception.Message}");
            }
        }

        Check.True(wrong.Count == 0, string.Join("\n", wrong));
    }

    private sealed class Stopped(string message) : Exception(message);

    private sealed record Made(string Case, object?[] Fields);

    private sealed record FakeDatabase(string Name);

    private sealed record Answer(string? Failure, FakeDatabase? Database);

    private sealed class CoreWalker(CoreProgram program, string[] failures)
    {
        private const int StepBudget = 10_000;
        private readonly List<string> _events = [];
        private int _steps;

        public string Run(string function)
        {
            try
            {
                object? value = Call(function, [new FakeDatabase("db")]);
                _events.Add(Shown(value));
            }
            catch (Stopped stop)
            {
                _events.Add("stop: " + stop.Message);
            }

            return string.Join("; ", _events);
        }

        private static string Shown(object? value) => value switch
        {
            Made { Case: DatabaseTypes.ErrorName } error => $"{error.Fields[0]}",
            Made made => $"{made.Case}({string.Join(", ", made.Fields.Select(Shown))})",
            _ => $"{value}",
        };

        private object? Call(string name, object?[] arguments)
        {
            CoreFunction function = program.FindFunction(name) ?? throw new CheckFailedException($"no function '{name}'");
            var frame = new object?[function.Locals.Count];
            arguments.CopyTo(frame, 0);
            return Execute(function.Body, frame) is { Kind: CoreJumpKind.Return } left ? left.Value : null;
        }

        private Leaving? Execute(IReadOnlyList<CoreStatement> statements, object?[] frame)
        {
            foreach (CoreStatement statement in statements)
            {
                if (Execute(statement, frame) is { } leaving)
                {
                    return leaving;
                }
            }

            return null;
        }

        private Leaving? Execute(CoreStatement statement, object?[] frame)
        {
            Check.True(++_steps < StepBudget, "the program ends");
            switch (statement)
            {
                case CoreSet set:
                    frame[set.Local.Index] = Evaluate(set.Value, frame);
                    return null;
                case CoreDo run:
                    Evaluate(run.Value, frame);
                    return null;
                case CoreIf choice:
                    return Execute((bool)Evaluate(choice.Condition, frame)! ? choice.Then : choice.Else, frame);
                case CoreLoop loop:
                    return Loop(loop, frame);
                case CoreJump jump:
                    return new Leaving(jump.Kind, jump.Loop, jump.Value is null ? null : Evaluate(jump.Value, frame));
                case CoreCheck check:
                    return (bool)Evaluate(check.Condition, frame)! ? null : throw new Stopped(check.Description);
                default:
                    throw new CheckFailedException($"unexpected statement {statement.GetType().Name}");
            }
        }

        private Leaving? Loop(CoreLoop loop, object?[] frame)
        {
            while (true)
            {
                Execute(loop.Before, frame);
                if (!(bool)Evaluate(loop.Condition, frame)!)
                {
                    return null;
                }

                if (Execute(loop.Body, frame) is { } leaving)
                {
                    if (leaving.Kind == CoreJumpKind.Return || leaving.Loop != loop.Id)
                    {
                        return leaving;
                    }

                    if (leaving.Kind == CoreJumpKind.Break)
                    {
                        return null;
                    }
                }

                Execute(loop.Next, frame);
            }
        }

        private object? Evaluate(CoreExpression expression, object?[] frame)
        {
            switch (expression)
            {
                case CoreConstant constant:
                    return constant.Value;
                case CoreRead read:
                    return frame[read.Local.Index];
                case CoreConstruct made:
                    return new Made(made.Case, [.. made.Fields.Select(field => Evaluate(field, frame))]);
                case CoreIsCase test:
                    return ((Made)Evaluate(test.Value, frame)!).Case == test.Case;
                case CoreGetField field:
                    return ((Made)Evaluate(field.Value, frame)!).Fields[field.Field];
                case CoreCall call:
                    return Call(call.Function, [.. call.Arguments.Select(argument => Evaluate(argument, frame))]);
                case CoreAwait awaited:
                    return Evaluate(awaited.Call, frame);
                case CoreHandleCall call:
                    return Database(call, (FakeDatabase)Evaluate(call.Database!, frame)!);
                case CoreHandleValue { Part: CoreHandlePart.NewValues }:
                    return null;
                case CoreHandleValue value:
                    return Part(value.Part, (Answer)Evaluate(value.Arguments[0], frame)!);
                case CorePrimitive primitive:
                    return Apply(primitive, [.. primitive.Arguments.Select(argument => Evaluate(argument, frame))]);
                default:
                    throw new CheckFailedException($"unexpected expression {expression.GetType().Name}");
            }
        }

        private Answer Database(CoreHandleCall call, FakeDatabase database)
        {
            string step = call.Function == "change" ? call.Command!.Written.Split(' ')[1] : $"{call.Action}";
            _events.Add($"{database.Name}.{step}");
            return new Answer(
                failures.Contains(step) ? step + " failed" : null,
                call.Action == CoreHandleAction.Begin ? new FakeDatabase("inside") : null);
        }

        private static object? Part(CoreHandlePart part, Answer answer) => part switch
        {
            CoreHandlePart.Failed => answer.Failure is not null,
            CoreHandlePart.FailureKind or CoreHandlePart.FailureMessage => answer.Failure ?? throw new CheckFailedException("a failure was read from a success"),
            CoreHandlePart.Opened => answer.Database ?? throw new CheckFailedException("no database was opened"),
            CoreHandlePart.Changed => 1L,
            _ => throw new CheckFailedException($"unexpected part {part}"),
        };

        private static object Apply(CorePrimitive primitive, object?[] values) => primitive.Operation switch
        {
            CoreOperation.AddInt => (long)values[0]! + (long)values[1]!,
            CoreOperation.Less => (long)values[0]! < (long)values[1]!,
            CoreOperation.LessEqual => (long)values[0]! <= (long)values[1]!,
            CoreOperation.Greater => (long)values[0]! > (long)values[1]!,
            CoreOperation.Equal => Equals(values[0], values[1]),
            _ => throw new CheckFailedException($"unexpected operation {primitive.Operation}"),
        };
    }

    private sealed record Leaving(CoreJumpKind Kind, int? Loop, object? Value);
}
