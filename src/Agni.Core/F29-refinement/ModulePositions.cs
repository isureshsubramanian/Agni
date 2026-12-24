using Agni.Diagnostics;

namespace Agni.Core;

internal sealed class ModulePositions(int offset, TextSpan? place = null)
{
    private readonly Dictionary<CoreLocal, CoreLocal> locals = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<CoreExpression, CoreExpression> expressions = new(ReferenceEqualityComparer.Instance);

    public TextSpan At(TextSpan span) => place ?? new(span.Start + offset, span.Length);

    public CoreFunction Function(CoreFunction function) => function with
    {
        Span = At(function.Span),
        NameSpan = At(function.NameSpan),
        Parameters = [.. function.Parameters.Select(Local)],
        Locals = [.. function.Locals.Select(Local)],
        Body = Statements(function.Body),
        EntryChecks = Statements(function.EntryChecks),
        SequenceEntryChecks = Statements(function.SequenceEntryChecks),
        CallbackChecks = Statements(function.CallbackChecks),
        Promises = [.. function.Promises.Select(p => p with { Span = At(p.Span) })],
        InheritedPromises = [.. function.InheritedPromises.Select(p => p with { Span = At(p.Span) })],
        Decreases = function.Decreases is { } decreases ? Promise(decreases) : null,
    };

    private CoreLocal Local(CoreLocal local)
    {
        if (place is not null)
        {
            return local;
        }

        if (!locals.TryGetValue(local, out CoreLocal? moved))
        {
            moved = local with { Span = At(local.Span) };
            locals.Add(local, moved);
        }

        return moved;
    }

    private CoreLoopPromise Promise(CoreLoopPromise promise) => promise with
    {
        Span = At(promise.Span),
        Arguments = Expressions(promise.Arguments),
    };

    private CoreExpression[] Expressions(IEnumerable<CoreExpression> items) => [.. items.Select(Expression)];

    public CoreStatement[] Statements(IEnumerable<CoreStatement> items) => [.. items.Select(Statement)];

    private CoreStatement Statement(CoreStatement statement)
    {
        CoreStatement moved = statement switch
        {
            CoreSet set => set with { Local = Local(set.Local), Value = Expression(set.Value) },
            CoreDo run => run with { Value = Expression(run.Value) },
            CoreIf choice => choice with { Condition = Expression(choice.Condition), Then = Statements(choice.Then), Else = Statements(choice.Else) },
            CoreLoop loop => loop with
            {
                Before = Statements(loop.Before),
                Condition = Expression(loop.Condition),
                Body = Statements(loop.Body),
                Next = Statements(loop.Next),
                Promises = [.. loop.Promises.Select(Promise)],
                Counter = loop.Counter is { } count ? new CoreLoopCounter(Local(count.Counter), Local(count.End)) : null,
                Quantifier = loop.Quantifier is { } quantifier ? Quantifier(quantifier) : null,
            },
            CoreSequenceLoop loop => loop with
            {
                Source = Expression(loop.Source),
                Item = loop.Item is { } item ? Local(item) : null,
                Before = Statements(loop.Before),
                Body = Statements(loop.Body),
                Promises = [.. loop.Promises.Select(Promise)],
            },
            CoreYield yield => yield with { Value = Expression(yield.Value) },
            CoreJump jump => jump with { Value = jump.Value is { } value ? Expression(value) : null },
            CoreCheck check => check with
            {
                Condition = Expression(check.Condition),
                RangePath = check.RangePath is { } path ? Expression(path) : null,
            },
            CoreProof proof => proof with
            {
                Steps = Statements(proof.Steps),
                Goals = [.. proof.Goals.Select(goal => goal with { Condition = Expression(goal.Condition), Span = At(goal.Span) })],
                Conclusion = proof.Conclusion is { } conclusion ? Expression(conclusion) : null,
            },
            _ => throw new InvalidOperationException("Unknown core statement " + statement.GetType().Name),
        };
        return moved with { Span = At(statement.Span) };
    }

    private CoreQuantifierLoop Quantifier(CoreQuantifierLoop loop) => loop with
    {
        Result = Local(loop.Result),
        Item = Local(loop.Item),
        Items = loop.Items is { } items ? Local(items) : null,
        Index = Local(loop.Index),
        End = Local(loop.End),
        BodyPrelude = Statements(loop.BodyPrelude),
        Body = Expression(loop.Body),
    };

    public CoreExpression Expression(CoreExpression expression)
    {
        if (!expressions.TryGetValue(expression, out CoreExpression? moved))
        {
            moved = expression switch
            {
                CoreConstant constant => constant,
                CoreRead read => read with { Local = Local(read.Local) },
                CoreRef reference => reference with { Local = Local(reference.Local) },
                CorePrimitive primitive => primitive with { Arguments = Expressions(primitive.Arguments) },
                CoreInterfaceCall call => call with { Target = Expression(call.Target), Arguments = Expressions(call.Arguments) },
                CoreCall call => call with { Arguments = Expressions(call.Arguments) },
                CoreChoose choice => choice with
                {
                    Condition = Expression(choice.Condition), WhenTrue = Expression(choice.WhenTrue), WhenFalse = Expression(choice.WhenFalse),
                },
                CoreConstruct made => made with { Fields = Expressions(made.Fields) },
                CoreIsCase test => test with { Value = Expression(test.Value) },
                CoreGetField field => field with { Value = Expression(field.Value) },
                CoreForeignCall call => call with { Arguments = Expressions(call.Arguments) },
                CoreDatabaseCall call => call with
                {
                    Database = call.Database is { } database ? Expression(database) : null,
                    Values = call.Values is { } values ? Expression(values) : null,
                    Most = call.Most is { } most ? Expression(most) : null,
                },
                CoreDatabaseValue value => value with { Arguments = Expressions(value.Arguments) },
                CoreAwait wait => wait with { Call = Expression(wait.Call) },
                CoreFunctionValue value => value with { Captures = value.Captures is { } captured ? Expression(captured) : null },
                _ => throw new InvalidOperationException("Unknown core expression " + expression.GetType().Name),
            };
            moved = moved with { Span = At(expression.Span) };
            expressions.Add(expression, moved);
        }

        return moved;
    }
}
