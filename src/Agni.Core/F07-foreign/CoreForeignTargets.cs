namespace Agni.Core;

public static class CoreForeignTargets
{
    public static IReadOnlyList<CoreForeignTarget> Of(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        var found = new List<CoreForeignTarget>();
        var seen = new HashSet<CoreForeignTarget>();
        foreach (CoreFunction function in program.Functions.Concat(program.Tests))
        {
            Statements(function.EntryChecks, found, seen);
            Statements(function.Body, found, seen);
            Statements(function.SequenceEntryChecks, found, seen);
        }

        return found;
    }

    private static void Statements(IReadOnlyList<CoreStatement> statements, List<CoreForeignTarget> found, HashSet<CoreForeignTarget> seen)
    {
        foreach (CoreStatement statement in statements)
        {
            switch (statement)
            {
                case CoreSet set:
                    Expression(set.Value, found, seen);
                    break;
                case CoreDo run:
                    Expression(run.Value, found, seen);
                    break;
                case CoreIf choice:
                    Expression(choice.Condition, found, seen);
                    Statements(choice.Then, found, seen);
                    Statements(choice.Else, found, seen);
                    break;
                case CoreYield item:
                    Expression(item.Value, found, seen);
                    break;
                case CoreSequenceLoop loop:
                    Expression(loop.Source, found, seen);
                    Statements(loop.Before, found, seen);
                    Statements(loop.Body, found, seen);
                    break;
                case CoreLoop loop:
                    Statements(loop.Before, found, seen);
                    Expression(loop.Condition, found, seen);
                    Statements(loop.Body, found, seen);
                    Statements(loop.Next, found, seen);
                    foreach (CoreLoopPromise promise in loop.Promises)
                    {
                        All(promise.Arguments, found, seen);
                    }

                    if (loop.Quantifier is { } quantifier)
                    {
                        Statements(quantifier.BodyPrelude, found, seen);
                        Expression(quantifier.Body, found, seen);
                    }

                    break;
                case CoreJump { Value: { } value }:
                    Expression(value, found, seen);
                    break;
                case CoreCheck check:
                    Expression(check.Condition, found, seen);
                    break;
                default:
                    break;
            }
        }
    }

    private static void Expression(CoreExpression expression, List<CoreForeignTarget> found, HashSet<CoreForeignTarget> seen)
    {
        switch (expression)
        {
            case CoreForeignCall foreign:
                if (seen.Add(foreign.Target))
                {
                    found.Add(foreign.Target);
                }

                All(foreign.Arguments, found, seen);
                break;
            case CoreInterfaceCall dispatch:
                Expression(dispatch.Target, found, seen);
                All(dispatch.Arguments, found, seen);
                break;
            case CoreCall call:
                All(call.Arguments, found, seen);
                break;
            case CoreAwait awaited:
                Expression(awaited.Call, found, seen);
                break;
            case CoreDatabaseCall database:
                All(database.Parts, found, seen);
                break;
            case CoreDatabaseValue database:
                All(database.Arguments, found, seen);
                break;
            case CorePrimitive primitive:
                All(primitive.Arguments, found, seen);
                break;
            case CoreFunctionValue { Captures: { } captures }:
                Expression(captures, found, seen);
                break;
            case CoreConstruct made:
                All(made.Fields, found, seen);
                break;
            case CoreIsCase test:
                Expression(test.Value, found, seen);
                break;
            case CoreGetField field:
                Expression(field.Value, found, seen);
                break;
            case CoreChoose choose:
                Expression(choose.Condition, found, seen);
                Expression(choose.WhenTrue, found, seen);
                Expression(choose.WhenFalse, found, seen);
                break;
            default:
                break;
        }
    }

    private static void All(IReadOnlyList<CoreExpression> expressions, List<CoreForeignTarget> found, HashSet<CoreForeignTarget> seen)
    {
        foreach (CoreExpression expression in expressions)
        {
            Expression(expression, found, seen);
        }
    }
}
