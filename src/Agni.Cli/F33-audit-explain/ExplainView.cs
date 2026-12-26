using System.Globalization;
using Agni.Core;
using Agni.Diagnostics;
using Agni.Obligations;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Cli;

internal sealed record ExplainGoal(
    SourceFile File,
    string ShownFunction,
    string Id,
    string Kind,
    int Line,
    int Column,
    int EndLine,
    string Goal,
    Func<IReadOnlyList<string>> Known,
    string Verdict,
    string Reason,
    Counterexample? Counterexample)
{
    public string GoalWithoutPlace { get; init; } = Goal;
}

internal static class ExplainView
{
    public static IReadOnlyList<ExplainGoal> Collect(CheckedProgram checkedProgram, CoreProgram program, VerificationReport report)
    {
        ArgumentNullException.ThrowIfNull(checkedProgram);
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(report);
        report = WrittenVerdicts.ForReport(program, report);
        var files = new ExplainFiles(checkedProgram, program);
        IReadOnlyList<HoleView> realHoles = ProgramCommands.Holes(checkedProgram, program);
        var goals = new List<ExplainGoal>();

        foreach (PromiseVerdict promise in report.Promises)
        {
            (int line, int column, int endLine) = Place(program, promise.Promise.Span);
            int? bound = promise.IsBounded ? promise.Bound : null;
            string verdict = promise.NoCaller
                ? VerifyCommand.NoCallerWord
                : VerifyCommand.Word(promise.Proved, promise.Counterexample, bound);
            Func<IReadOnlyList<string>> known = () => promise.Promise.Kind == CorePromiseKind.Ensures
                ? EnsuresKnown(files, promise, report.Results)
                : RequiresKnown(files, promise, report.Results);
            goals.Add(new ExplainGoal(
                program.SourceAt(promise.Promise.Span),
                program.ShownName(promise.Function),
                VerifyCommand.StableId(program, promise.Function),
                promise.Promise.Kind == CorePromiseKind.Requires ? "requires" : "ensures",
                line,
                column,
                endLine,
                promise.Promise.Text,
                known,
                verdict,
                promise.Reason,
                promise.Counterexample));
        }

        foreach (LoopVerdict loop in report.Loops)
        {
            (int line, int column, int endLine) = Place(program, loop.Promise.Span);
            goals.Add(new ExplainGoal(
                program.SourceAt(loop.Promise.Span),
                program.ShownName(loop.Function),
                VerifyCommand.StableId(program, loop.Function),
                loop.Promise.IsInvariant ? "invariant" : "decreases",
                line,
                column,
                endLine,
                loop.Promise.Text,
                () => LoopKnown(files, loop, report.Results),
                VerifyCommand.Word(loop.Proved, loop.Counterexample, null),
                loop.Reason,
                loop.Counterexample));
        }

        foreach (AssertVerdict assert in report.InnerChecks)
        {
            (int line, int column, int endLine) = Place(program, assert.Check.Span);
            goals.Add(new ExplainGoal(
                program.SourceAt(assert.Check.Span),
                program.ShownName(assert.Function),
                VerifyCommand.StableId(program, assert.Function),
                assert.Check.IsRangeFit ? "range fit" : assert.Check.IsUnwrap ? "unwrap" : assert.Check.IsExitCode ? "exit code" : "assert",
                line,
                column,
                endLine,
                VerifyCommand.CheckText(assert.Check),
                () => files.KnownBefore(assert.Check.Span),
                VerifyCommand.Word(assert.Proved, assert.Counterexample, assert.IsBounded ? assert.Bound : null),
                assert.Reason,
                assert.Counterexample));
        }

        foreach (DotNetCallVerdict call in report.DotNetCalls)
        {
            (int line, int column, int endLine) = Place(program, call.Call.Span);
            goals.Add(new ExplainGoal(
                program.SourceAt(call.Call.Span),
                program.ShownName(call.Function),
                VerifyCommand.StableId(program, call.Function),
                ".NET call",
                line,
                column,
                endLine,
                VerifyCommand.DotNetText(program, call),
                () => files.KnownBefore(call.Call.Span),
                VerifyCommand.Word(false, null, null),
                call.Reason,
                null));
        }

        foreach (KeeperVerdict keeper in report.Keepers)
        {
            (int line, int column, int endLine) = Place(program, keeper.Check.Span);
            goals.Add(new ExplainGoal(
                program.SourceAt(keeper.Check.Span),
                program.ShownName(keeper.Function),
                VerifyCommand.StableId(program, keeper.Function),
                "keeper",
                line,
                column,
                endLine,
                keeper.Shown,
                () => files.KnownBefore(keeper.Check.Span),
                VerifyCommand.Word(keeper.Proved, keeper.Counterexample, keeper.IsBounded ? keeper.Bound : null),
                keeper.Reason,
                keeper.Counterexample));
        }

        foreach (OverflowVerdict overflow in report.Overflows)
        {
            (int line, int column, int endLine) = Place(program, overflow.Operation.Span);
            int? bound = overflow.IsBounded ? overflow.Bound : null;
            var (description, rule) = ArithmeticGoal(files, overflow);
            goals.Add(new ExplainGoal(
                program.SourceAt(overflow.Operation.Span),
                program.ShownName(overflow.Function),
                VerifyCommand.StableId(program, overflow.Function),
                "arithmetic",
                line,
                column,
                endLine,
                description + " at " + Verifier.Where(program, overflow.Operation.Span) + rule,
                () => files.KnownBefore(overflow.Operation.Span),
                VerifyCommand.Word(overflow.Proved, overflow.Counterexample, bound),
                overflow.Reason,
                overflow.Counterexample) { GoalWithoutPlace = description + rule });
        }

        foreach (ProofStepVerdict step in report.ProofSteps)
        {
            (int line, int column, int endLine) = Place(program, step.Span);
            string kind = step.Kind switch
            {
                ProofStepKind.CalcStep => "calc-step",
                ProofStepKind.Assert => "assert",
                ProofStepKind.Hole => "hole",
                _ => "lemma-call",
            };
            HoleView? realHole = step.Kind == ProofStepKind.Hole
                ? realHoles.FirstOrDefault(h => h.Span == step.Span)
                : null;
            string goalText = realHole is not null
                ? (realHole.Goal.Count == 0 ? "nothing is promised here (no 'ensures' line)" : string.Join(" and ", realHole.Goal))
                : step.Text;
            Func<IReadOnlyList<string>> known = () => realHole is not null
                ? realHole.Known
                : files.KnownBefore(step.Span);
            goals.Add(new ExplainGoal(
                program.SourceAt(step.Span),
                program.ShownName(step.Function),
                VerifyCommand.StableId(program, step.Function),
                kind,
                line,
                column,
                endLine,
                goalText,
                known,
                step.Proved ? VerifyCommand.ProvedWord : VerifyCommand.NotSureWord,
                step.Reason,
                null)
            {
                GoalWithoutPlace = step.Kind switch
                {
                    ProofStepKind.CalcStep => step.Step.Goals[step.Position - 1].Text,
                    ProofStepKind.Hole when realHole is null => "hole ??",
                    _ => goalText,
                },
            });
        }

        return [.. goals.OrderBy(static g => Path.GetFileName(g.File.Path), StringComparer.Ordinal).ThenBy(static g => g.Line).ThenBy(static g => g.Column)];
    }

    private static (int Line, int Column, int EndLine) Place(CoreProgram program, TextSpan span)
    {
        LinePosition start = program.PositionAt(span.Start, span);
        int endOffset = span.Length > 0 ? Math.Max(span.Start, span.End - 1) : span.Start;
        LinePosition end = program.PositionAt(endOffset, span);
        return (start.Line, start.Column, end.Line);
    }

    private static (string Description, string Rule) ArithmeticGoal(ExplainFiles files, OverflowVerdict overflow)
    {
        string symbol = overflow.Operation.Operation switch
        {
            CoreOperation.RoundToInt => ".round()",
            CoreOperation.TextPart => "the text slice",
            CoreOperation.TextAt => "the text index",
            CoreOperation.ListGet or CoreOperation.ListSet => "the list index",
            CoreOperation.ListSlice => "the list slice",
            _ => CoreOperations.Symbol(overflow.Operation.Operation),
        };
        string rule = overflow.Operation.Operation switch
        {
            CoreOperation.DivideInt => " cannot overflow or divide by zero",
            CoreOperation.RemainderInt => " cannot divide by zero",
            CoreOperation.RoundToInt => " must produce a value that fits in Int",
            CoreOperation.ShiftLeft or CoreOperation.ShiftRight => " has a count from 0 to 63",
            CoreOperation.TextPart or CoreOperation.TextAt => " stays inside the text",
            CoreOperation.TextSplit or CoreOperation.TextReplace => " never looks for an empty text",
            CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListSet => " stays inside the list",
            _ => " cannot overflow",
        };
        (CheckedFile file, TextSpan local) = files.Locate(overflow.Operation.Span);
        SyntaxTree tree = file.Tree;
        SyntaxNode? owner = FindOperatorOwner(tree.Root, local);
        string shown = overflow.Operation.Operation is CoreOperation.ListGet or CoreOperation.ListSlice or CoreOperation.ListSet
            or CoreOperation.TextAt or CoreOperation.TextPart ? symbol
            : "'" + symbol + "'";
        return (owner is null ? shown : shown + " in " + Formatter.OneLine(tree, owner), rule);
    }

    private static SyntaxNode? FindOperatorOwner(SyntaxNode root, TextSpan operatorSpan)
    {
        SyntaxNode? best = null;
        foreach (SyntaxNode node in root.DescendantNodesAndSelf())
        {
            if (node.Kind is SyntaxKind.BinaryExpression or SyntaxKind.UnaryExpression or SyntaxKind.AssignmentStatement or SyntaxKind.IndexExpression
                && Contains(node.Span, operatorSpan)
                && node.ChildTokens().Any(t => t.Span == operatorSpan)
                || (node.Kind == SyntaxKind.CallExpression
                    && new CallSyntax(node).Callee is { Kind: SyntaxKind.FieldAccessExpression } callee
                    && new FieldAccessSyntax(callee).Name.Span == operatorSpan))
            {
                best = node;
            }
        }

        return best;
    }

    private static IReadOnlyList<string> EnsuresKnown(
        ExplainFiles files,
        PromiseVerdict promise,
        IReadOnlyList<ObligationResult> results)
    {
        List<ObligationResult> mine = [.. results.Where(r => r.Obligation.Kind == ObligationKind.Ensures
            && string.Equals(r.Obligation.Function, promise.Function, StringComparison.Ordinal)
            && string.Equals(r.Obligation.Helper, promise.Promise.Helper, StringComparison.Ordinal))];
        return KnownAtSites(files, mine);
    }

    private static IReadOnlyList<string> RequiresKnown(
        ExplainFiles files,
        PromiseVerdict promise,
        IReadOnlyList<ObligationResult> results)
    {
        List<ObligationResult> calls = [.. results.Where(r => r.Obligation.Kind == ObligationKind.Requires
            && string.Equals(r.Obligation.Helper, promise.Promise.Helper, StringComparison.Ordinal))];
        return KnownAtSites(files, calls);
    }

    private static IReadOnlyList<string> KnownAtSites(ExplainFiles files, List<ObligationResult> sites)
    {
        if (sites.Count == 0)
        {
            return [];
        }

        ObligationResult? failed = sites.FirstOrDefault(static r => r.Counterexample is not null)
            ?? sites.FirstOrDefault(static r => !r.Proved && !r.ReliesOnUnproved)
            ?? sites.FirstOrDefault(static r => !r.Proved);
        if (failed is not null)
        {
            return files.KnownBefore(failed.Obligation.Span);
        }

        TextSpan[] spans = [.. sites.Select(static c => c.Obligation.Span).Distinct()];
        IReadOnlyList<string> shared = files.KnownBefore(spans[0]);
        for (int i = 1; i < spans.Length && shared.Count > 0; i++)
        {
            var next = new HashSet<string>(files.KnownBefore(spans[i]), StringComparer.Ordinal);
            shared = [.. shared.Where(next.Contains)];
        }

        return shared;
    }

    private static IReadOnlyList<string> LoopKnown(
        ExplainFiles files,
        LoopVerdict loop,
        IReadOnlyList<ObligationResult> results)
    {
        (CheckedFile checkedFile, TextSpan promiseSpan) = files.Locate(loop.Promise.Span);
        SyntaxNode? declaration = FindDeclaration(checkedFile.Tree.Root, promiseSpan);
        if (declaration is null)
        {
            return [];
        }

        SyntaxNode? loopNode = declaration.DescendantNodesAndSelf()
            .LastOrDefault(n => n.Kind is SyntaxKind.WhileStatement or SyntaxKind.ForStatement && Contains(n.Span, promiseSpan));
        if (loopNode is not null)
        {
            if ((!loop.Promise.IsInvariant || loop.Failure == LoopFailure.Kept)
                && loopNode.ChildNode(SyntaxKind.Block) is { } loopBody)
            {
                return KnownAtEndOfBlock(checkedFile, declaration, loopBody);
            }

            return KnownBefore(checkedFile, promiseSpan);
        }

        List<ObligationResult> mine = [.. results.Where(r => string.Equals(r.Obligation.Helper, loop.Promise.Helper, StringComparison.Ordinal))];
        ObligationResult? failedCall = mine.FirstOrDefault(r => !r.Proved && r.Obligation.Span != loop.Promise.Span);
        if (failedCall is not null)
        {
            return files.KnownBefore(failedCall.Obligation.Span);
        }

        List<TextSpan> callSpans = [.. mine.Select(static r => r.Obligation.Span).Where(s => s != loop.Promise.Span).Distinct()];
        if (callSpans.Count == 1)
        {
            return files.KnownBefore(callSpans[0]);
        }

        if (declaration.Kind == SyntaxKind.FunctionDeclaration)
        {
            SyntaxNode body = new FunctionSyntax(declaration).Body;
            return KnownAtStartOfBlock(checkedFile, declaration, body);
        }

        return [];
    }

    public static IReadOnlyList<string> KnownBefore(CheckedFile checkedFile, TextSpan targetSpan)
    {
        ArgumentNullException.ThrowIfNull(checkedFile);
        SyntaxNode? declaration = FindDeclaration(checkedFile.Tree.Root, targetSpan);
        if (declaration is null)
        {
            return [];
        }

        var holeSpan = new TextSpan(targetSpan.Start, 0);
        SyntaxNode hole = MakeVirtualHole(holeSpan);
        SyntaxNode? rewritten = TryInsertBefore(declaration, targetSpan, hole);
        return rewritten is null ? [] : DescribeVirtualHole(checkedFile, rewritten, holeSpan);
    }

    private static IReadOnlyList<string> KnownAtEndOfBlock(CheckedFile checkedFile, SyntaxNode declaration, SyntaxNode targetBlock)
    {
        var holeSpan = new TextSpan(targetBlock.LastToken.Span.Start, 0);
        SyntaxNode hole = MakeVirtualHole(holeSpan);
        SyntaxNode? rewritten = ReplaceBlock(declaration, targetBlock, InsertBeforeCloseBrace(targetBlock, hole));
        return rewritten is null ? [] : DescribeVirtualHole(checkedFile, rewritten, holeSpan);
    }

    private static IReadOnlyList<string> KnownAtStartOfBlock(CheckedFile checkedFile, SyntaxNode declaration, SyntaxNode targetBlock)
    {
        var holeSpan = new TextSpan(targetBlock.FirstToken.Span.End, 0);
        SyntaxNode hole = MakeVirtualHole(holeSpan);
        var children = new List<SyntaxElement>(targetBlock.Children.Count + 1) { targetBlock.Children[0], hole };
        for (int i = 1; i < targetBlock.Children.Count; i++)
        {
            children.Add(targetBlock.Children[i]);
        }

        SyntaxNode? rewritten = ReplaceBlock(declaration, targetBlock, new SyntaxNode(SyntaxKind.Block, children));
        return rewritten is null ? [] : DescribeVirtualHole(checkedFile, rewritten, holeSpan);
    }

    private static IReadOnlyList<string> DescribeVirtualHole(CheckedFile checkedFile, SyntaxNode rewrittenDeclaration, TextSpan holeSpan)
    {
        var virtualRoot = new SyntaxNode(SyntaxKind.File, [rewrittenDeclaration]);
        var virtualTree = new SyntaxTree(checkedFile.Tree.File, virtualRoot, []);
        IReadOnlyList<HoleView> holes = ProofCode.Holes(virtualTree, checkedFile.SymbolOf);
        return holes.FirstOrDefault(h => h.Span == holeSpan)?.Known ?? [];
    }

    private static SyntaxNode MakeVirtualHole(TextSpan holeSpan)
    {
        var question = new SyntaxToken(new Token(TokenKind.Question, holeSpan, holeSpan));
        return new SyntaxNode(SyntaxKind.HoleStatement, [question, question]);
    }

    private static SyntaxNode? ReplaceBlock(SyntaxNode current, SyntaxNode targetBlock, SyntaxNode replacement)
    {
        if (ReferenceEquals(current, targetBlock))
        {
            return replacement;
        }

        for (int i = 0; i < current.Children.Count; i++)
        {
            if (current.Children[i] is SyntaxNode child && Contains(child.Span, targetBlock.Span))
            {
                SyntaxNode? updated = ReplaceBlock(child, targetBlock, replacement);
                if (updated is not null)
                {
                    return WithChild(current, i, updated);
                }
            }
        }

        return null;
    }

    private static SyntaxNode? TryInsertBefore(SyntaxNode current, TextSpan targetSpan, SyntaxNode hole)
    {
        if (current.Kind == SyntaxKind.IfExpression)
        {
            for (int i = 0; i < current.Children.Count; i++)
            {
                if (current.Children[i] is SyntaxNode { Kind: SyntaxKind.ElseIfClause } clause
                    && Contains(clause.Span, targetSpan)
                    && clause.ChildNode(SyntaxKind.Block) is { } clauseBlock
                    && !Contains(clauseBlock.Span, targetSpan))
                {
                    SyntaxToken elseToken = clause.FirstToken;
                    var replacement = new SyntaxNode(SyntaxKind.ElseClause, [elseToken, SingleHoleBlock(hole, clauseBlock.LastToken)]);
                    return WithChild(current, i, replacement);
                }
            }
        }

        if (current.Kind == SyntaxKind.WhileStatement
            && current.ChildNodes().FirstOrDefault(static n => SyntaxFacts.IsExpression(n.Kind)) is { } condition
            && Contains(condition.Span, targetSpan)
            && current.ChildNode(SyntaxKind.Block) is { } whileBlock)
        {
            var children = new List<SyntaxElement>();
            foreach (SyntaxElement element in current.Children)
            {
                if (ReferenceEquals(element, condition))
                {
                    continue;
                }

                children.Add(ReferenceEquals(element, whileBlock) ? SingleHoleBlock(hole, whileBlock.LastToken) : element);
            }

            return new SyntaxNode(SyntaxKind.WhileStatement, children);
        }

        for (int i = 0; i < current.Children.Count; i++)
        {
            if (current.Children[i] is SyntaxNode child && Contains(child.Span, targetSpan))
            {
                SyntaxNode? deeper = TryInsertBefore(child, targetSpan, hole);
                if (deeper is not null)
                {
                    return WithChild(current, i, deeper);
                }

                if (current.Kind == SyntaxKind.Block)
                {
                    return InsertAt(current, i, hole);
                }

                if (current.Kind == SyntaxKind.MatchArm && current.ChildNode(SyntaxKind.Block) is null)
                {
                    var openAt = new TextSpan(child.Span.Start, 0);
                    var closeAt = new TextSpan(child.Span.End, 0);
                    var open = new SyntaxToken(new Token(TokenKind.OpenBrace, openAt, openAt));
                    var close = new SyntaxToken(new Token(TokenKind.CloseBrace, closeAt, closeAt));
                    var wrapped = new SyntaxNode(SyntaxKind.Block, [open, hole, child, close]);
                    return WithChild(current, i, wrapped);
                }
            }
        }

        if (current.Kind == SyntaxKind.Block && Contains(current.Span, targetSpan))
        {
            return InsertBeforeCloseBrace(current, hole);
        }

        return null;
    }

    private static SyntaxNode SingleHoleBlock(SyntaxNode hole, SyntaxToken closeToken)
    {
        var open = new SyntaxToken(new Token(TokenKind.OpenBrace, hole.Span, hole.Span));
        return new SyntaxNode(SyntaxKind.Block, [open, hole, closeToken]);
    }

    private static SyntaxNode InsertBeforeCloseBrace(SyntaxNode block, SyntaxNode hole) =>
        InsertAt(block, Math.Max(1, block.Children.Count - 1), hole);

    private static SyntaxNode InsertAt(SyntaxNode parent, int index, SyntaxElement inserted)
    {
        var children = new List<SyntaxElement>(parent.Children.Count + 1);
        for (int i = 0; i < parent.Children.Count; i++)
        {
            if (i == index)
            {
                children.Add(inserted);
            }

            children.Add(parent.Children[i]);
        }

        return new SyntaxNode(parent.Kind, children);
    }

    private static SyntaxNode WithChild(SyntaxNode parent, int index, SyntaxElement replacement)
    {
        var children = new List<SyntaxElement>(parent.Children);
        children[index] = replacement;
        return new SyntaxNode(parent.Kind, children);
    }

    public static SyntaxNode? FindDeclaration(SyntaxNode root, TextSpan target)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (SyntaxNode item in root.ChildNodes())
        {
            if (item.Kind is SyntaxKind.FunctionDeclaration or SyntaxKind.TestDeclaration && Contains(item.Span, target))
            {
                return item;
            }

            if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration && Contains(item.Span, target))
            {
                foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes())))
                {
                    if (member.Kind == SyntaxKind.FunctionDeclaration && Contains(member.Span, target))
                    {
                        return member;
                    }
                }
            }
        }

        return null;
    }

    public static int? DeclaredLineOfId(SyntaxTree tree, string id)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(id);
        int fnMark = id.IndexOf(".fn@", StringComparison.Ordinal);
        if (fnMark > 0)
        {
            string rest = id[(fnMark + ".fn@".Length)..];
            int colon = rest.IndexOf(':', StringComparison.Ordinal);
            string linePart = colon >= 0 ? rest[..colon] : rest;
            if (int.TryParse(linePart, NumberStyles.None, CultureInfo.InvariantCulture, out int liftedLine) && liftedLine >= 1)
            {
                return liftedLine;
            }
        }

        foreach (SyntaxNode item in tree.Root.ChildNodes())
        {
            if (item.Kind == SyntaxKind.FunctionDeclaration)
            {
                var function = new FunctionSyntax(item);
                if (string.Equals(tree.TextOf(function.Name), id, StringComparison.Ordinal))
                {
                    return tree.File.GetLine(item.Span.Start);
                }
            }
            else if (item.Kind is SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration)
            {
                SyntaxToken? ownerToken = item.ChildTokens().FirstOrDefault(static t => t.Kind is TokenKind.Name or TokenKind.TypeName && !t.IsMissing);
                if (ownerToken is null)
                {
                    continue;
                }

                string prefix = tree.TextOf(ownerToken) + ".";
                if (!id.StartsWith(prefix, StringComparison.Ordinal))
                {
                    continue;
                }

                string memberName = id[prefix.Length..];
                foreach (SyntaxNode member in item.ChildNodes().Concat(item.ChildNodes().SelectMany(static n => n.ChildNodes())))
                {
                    if (member.Kind == SyntaxKind.FunctionDeclaration
                        && string.Equals(tree.TextOf(new FunctionSyntax(member).Name), memberName, StringComparison.Ordinal))
                    {
                        return tree.File.GetLine(member.Span.Start);
                    }
                }
            }
        }

        return null;
    }

    private static bool Contains(TextSpan outer, TextSpan inner) =>
        outer.Start <= inner.Start && inner.End <= outer.End;
}

internal sealed class ExplainFiles(CheckedProgram checkedProgram, CoreProgram program)
{
    public (CheckedFile File, TextSpan Span) Locate(TextSpan span) =>
        program.ModuleAt(span) is { } module && checkedProgram.Files.GetValueOrDefault(module.Name) is { } file
            ? (file, new TextSpan(span.Start - module.Offset, span.Length))
            : (checkedProgram.EntryFile, span);

    public IReadOnlyList<string> KnownBefore(TextSpan span)
    {
        (CheckedFile file, TextSpan local) = Locate(span);
        return ExplainView.KnownBefore(file, local);
    }
}
