using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private List<CoreStatement> LowerBlock(SyntaxNode block)
    {
        var statements = new List<CoreStatement>();
        LowerStatements(block, statements);
        return statements;
    }

    private void LowerStatements(SyntaxNode block, List<CoreStatement> into)
    {
        foreach (SyntaxNode statement in new BlockSyntax(block).Statements)
        {
            LowerStatement(statement, into);
        }
    }

    private void LowerStatement(SyntaxNode statement, List<CoreStatement> into)
    {
        if (LowerProof(statement, into))
        {
            return;
        }

        switch (statement.Kind)
        {
            case SyntaxKind.LetStatement:
                LowerBinding(statement, CoreLocalKind.Let, into);
                break;
            case SyntaxKind.VarStatement:
                LowerBinding(statement, CoreLocalKind.Var, into);
                break;
            case SyntaxKind.AssignmentStatement:
                LowerAssignment(statement, into);
                break;
            case SyntaxKind.YieldStatement:
                LowerYield(statement, into);
                break;
            case SyntaxKind.ReturnStatement:
                LowerReturn(statement, into);
                break;
            case SyntaxKind.BreakStatement:
                into.Add(new CoreJump(CoreJumpKind.Break, InnermostLoop(statement), null, statement.Span));
                break;
            case SyntaxKind.ContinueStatement:
                into.Add(new CoreJump(CoreJumpKind.Continue, InnermostLoop(statement), null, statement.Span));
                break;
            case SyntaxKind.AssertStatement:
                SyntaxNode condition = Expression(statement);
                CoreExpression check = LowerValue(condition, into);
                into.Add(new CoreCheck(CoreCheckKind.Assert, check, Formatter.OneLine(_file.Tree, condition), statement.Span));
                break;
            case SyntaxKind.WhileStatement:
                LowerWhile(statement, into);
                break;
            case SyntaxKind.ForStatement:
                LowerFor(statement, into);
                break;
            case SyntaxKind.WithStatement:
                LowerWith(statement, into, null);
                break;
            case SyntaxKind.ExpressionStatement:
            case SyntaxKind.MutCallStatement:
                LowerEffect(Expression(statement), statement.Span, into);
                break;
            default:
                throw Unexpected(statement, "is not part of the core form");
        }
    }

    private int InnermostLoop(SyntaxNode statement) =>
        _loops.Count > 0 ? _loops.Peek() : throw Unexpected(statement, "is outside a loop");

    private void LowerBinding(SyntaxNode statement, CoreLocalKind kind, List<CoreStatement> into)
    {
        if (TryLowerLetPattern(statement, into))
        {
            return;
        }

        SyntaxNode value = Expression(statement);
        if (_file.SymbolOf(statement) is not LocalSymbol symbol)
        {
            LowerEffect(value, statement.Span, into);
            return;
        }

        CoreExpression lowered = LowerValue(value, into);
        CoreLocal local = Declare(symbol, kind);
        into.Add(Set(local, lowered, statement.Span));
    }

    private void LowerAssignment(SyntaxNode statement, List<CoreStatement> into)
    {
        var assignment = new AssignmentSyntax(statement);
        SyntaxNode place = Unwrap(assignment.Target);
        if (place.Kind == SyntaxKind.FieldAccessExpression)
        {
            LowerFieldAssignment(statement, assignment, place, into);
            return;
        }

        if (_file.SymbolOf(place) is FieldSymbol)
        {
            LowerOwnFieldAssignment(statement, assignment, place, into);
            return;
        }

        CoreLocal local = LocalOf(place);
        SyntaxToken op = assignment.Operator;
        if (op.Kind == TokenKind.Equal)
        {
            CoreExpression value = LowerValue(assignment.Value, into);
            into.Add(Set(local, value, statement.Span));
            return;
        }

        var operands = new List<Lowered>
        {
            new([], new CoreRead(local, place.Span)),
            LowerPart(assignment.Value),
        };
        List<CoreExpression> values = Combine(operands, into);
        CoreOperation operation = Arithmetic(op, local.Type, statement);
        into.Add(Set(local, CheckedRange(place, new CorePrimitive(operation, values, local.Type, op.Span), into), statement.Span));
    }

    private void LowerReturn(SyntaxNode statement, List<CoreStatement> into)
    {
        SyntaxNode? value = FirstExpression(statement);
        if (value is null)
        {
            into.Add(new CoreJump(CoreJumpKind.Return, null, null, statement.Span));
            return;
        }

        if (_file.TypeOf(value).Kind == TypeKind.Nothing)
        {
            LowerEffect(value, statement.Span, into);
            into.Add(new CoreJump(CoreJumpKind.Return, null, null, statement.Span));
            return;
        }

        CoreExpression result = LowerValue(value, into);
        into.Add(new CoreJump(CoreJumpKind.Return, null, result, statement.Span));
    }

    private void LowerWhile(SyntaxNode statement, List<CoreStatement> into)
    {
        int id = _nextLoop++;
        List<CoreLoopPromise> promises = LowerLoopPromises(statement, null, null);
        List<CoreStatement> before = InvariantChecks(promises);
        CoreExpression condition = LowerValue(Expression(statement), before);
        _loops.Push(id);
        List<CoreStatement> body = LowerBlock(Block(statement));
        _loops.Pop();
        into.Add(new CoreLoop(id, before, condition, body, [], statement.Span) { Promises = promises });
    }

    private void LowerFor(SyntaxNode statement, List<CoreStatement> into)
    {
        LocalSymbol? symbol = _file.SymbolOf(statement) as LocalSymbol;
        SyntaxNode source = Expression(statement);
        SyntaxNode range = Unwrap(source);
        if (range.Kind != SyntaxKind.BinaryExpression || new BinarySyntax(range).Operator.Kind != TokenKind.DotDot)
        {
            LowerForEach(statement, symbol, source, into);
            return;
        }

        var ends = new BinarySyntax(range);

        CoreLocal counter = Temporary(CoreType.IntType, ends.Left.Span);
        CoreExpression start = LowerValue(ends.Left, into);
        into.Add(Set(counter, start, ends.Left.Span));
        CoreLocal end = Temporary(CoreType.IntType, ends.Right.Span);
        CoreExpression stop = LowerValue(ends.Right, into);
        into.Add(Set(end, stop, ends.Right.Span));

        int id = _nextLoop++;
        CoreLocal? item = symbol is null ? null : Declare(symbol, CoreLocalKind.LoopValue);
        TextSpan at = range.Span;
        var condition = new CorePrimitive(
            CoreOperation.Less,
            [new CoreRead(counter, at), new CoreRead(end, at)],
            CoreType.Bool,
            ends.Operator.Span);
        var body = new List<CoreStatement>();
        if (item is not null)
        {
            body.Add(Set(item, new CoreRead(counter, item.Span), item.Span));
        }

        _loops.Push(id);
        LowerStatements(Block(statement), body);
        _loops.Pop();
        var step = new CorePrimitive(
            CoreOperation.AddInt,
            [new CoreRead(counter, at), new CoreConstant(CoreType.IntType, 1L, at)],
            CoreType.IntType,
            ends.Operator.Span) { IsLoopIncrement = true };
        List<CoreLoopPromise> promises = LowerLoopPromises(statement, symbol, counter);
        into.Add(new CoreLoop(id, InvariantChecks(promises), condition, body, [Set(counter, step, at)], statement.Span)
        {
            Promises = promises,
            Counter = new CoreLoopCounter(counter, end),
        });
    }

    private void LowerEffect(SyntaxNode expression, TextSpan span, List<CoreStatement> into)
    {
        SyntaxNode inner = Unwrap(expression);
        if (inner.Kind == SyntaxKind.IfExpression)
        {
            LowerIfStatement(inner, into);
            return;
        }

        if (inner.Kind == SyntaxKind.MatchExpression)
        {
            LowerMatchStatement(inner, into);
            return;
        }

        if (inner.Kind == SyntaxKind.WithExpression)
        {
            LowerWith(inner, into, null);
            return;
        }

        if (LowerTryEffect(inner, into))
        {
            return;
        }

        CoreExpression value = LowerValue(inner, into);
        if (!ReferenceEquals(value, CallAlreadyDone))
        {
            into.Add(new CoreDo(value, span));
        }
    }

    private void LowerIfStatement(SyntaxNode ifExpression, List<CoreStatement> into)
    {
        List<Branch> branches = Branches(ifExpression);
        SyntaxNode? elseBody = new IfSyntax(ifExpression).ElseBody;
        into.AddRange(IfChain(branches, 0, elseBody));
    }

    private List<CoreStatement> IfChain(List<Branch> branches, int index, SyntaxNode? elseBody)
    {
        Branch branch = branches[index];
        var statements = new List<CoreStatement>();
        CoreExpression condition = LowerValue(branch.Condition, statements);
        List<CoreStatement> then = LowerBlock(branch.Body);
        List<CoreStatement> otherwise = index + 1 < branches.Count
            ? IfChain(branches, index + 1, elseBody)
            : elseBody is null ? [] : LowerBlock(elseBody);
        statements.Add(new CoreIf(condition, then, otherwise, branch.Span));
        return statements;
    }

    private static List<Branch> Branches(SyntaxNode ifExpression)
    {
        var branches = new List<Branch> { new(Expression(ifExpression), Block(ifExpression), ifExpression.Span) };
        foreach (SyntaxNode clause in ifExpression.ChildNodes().Where(n => n.Kind == SyntaxKind.ElseIfClause))
        {
            branches.Add(new Branch(Expression(clause), Block(clause), clause.Span));
        }

        return branches;
    }

    private sealed record Branch(SyntaxNode Condition, SyntaxNode Body, TextSpan Span);
}
