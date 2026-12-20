using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private bool StatementAlwaysLeaves(SyntaxNode statement)
    {
        switch (statement.Kind)
        {
            case SyntaxKind.ReturnStatement when _body is { IsSequence: true } && TreeReader.FirstExpression(statement) is not null:
                return false;
            case SyntaxKind.ReturnStatement:
            case SyntaxKind.BreakStatement:
            case SyntaxKind.ContinueStatement:
                return true;
            case SyntaxKind.WithStatement:
                return TreeReader.Block(statement) is { } visit && BlockAlwaysLeaves(visit);
            case SyntaxKind.ExpressionStatement:
                return TreeReader.FirstExpression(statement) is { } expression
                    && ((expression.Kind == SyntaxKind.IfExpression && IfAlwaysLeaves(expression))
                        || (expression.Kind == SyntaxKind.MatchExpression && MatchAlwaysLeaves(expression)));
            default:
                return false;
        }
    }

    private bool MatchAlwaysLeaves(SyntaxNode match)
    {
        if (!_exhaustiveMatches.Contains(match))
        {
            return false;
        }

        foreach (SyntaxNode arm in MatchArms(match))
        {
            SyntaxNode? body = ArmBody(arm);
            bool leaves = body is not null
                && (body.Kind == SyntaxKind.Block ? BlockAlwaysLeaves(body) : StatementAlwaysLeaves(body));
            if (!leaves)
            {
                return false;
            }
        }

        return true;
    }

    private SyntaxNode? FirstLeavingStatement(SyntaxNode block) =>
        TreeReader.Statements(block).FirstOrDefault(StatementAlwaysLeaves);

    private void ReportLinesThatNeverRun(SyntaxNode block)
    {
        if (block.Kind != SyntaxKind.Block || _broken.Contains(block) || block.ChildTokens().Any(t => t.IsMissing) || HasSyntaxErrors(block))
        {
            return;
        }

        SyntaxNode[] statements = [.. TreeReader.Statements(block)];
        int leaving = Array.FindIndex(statements, StatementAlwaysLeaves);
        if (leaving < 0 || leaving == statements.Length - 1)
        {
            return;
        }

        SyntaxNode first = statements[leaving + 1];
        SyntaxNode last = statements[^1];
        if (first.Kind is SyntaxKind.SkippedTokens || first.Span.IsEmpty
            || _file.GetLine(first.Span.Start) == _file.GetLine(statements[leaving].Span.End))
        {
            return;
        }

        string text = _file.Text;
        int lineStart = _file.GetLineSpan(_file.GetLine(first.Span.Start)).Start;
        int lastLine = _file.GetLine(Math.Max(last.Span.End - 1, last.Span.Start));
        TextSpan lastLineSpan = _file.GetLineSpan(lastLine);
        bool onlySpaceBefore = string.IsNullOrWhiteSpace(text[lineStart..first.Span.Start]);
        string after = text[last.Span.End..lastLineSpan.End].Trim();
        bool onlyCommentAfter = after.Length == 0 || after.StartsWith(CommentStart, StringComparison.Ordinal);
        bool wholeLines = onlySpaceBefore && onlyCommentAfter && _file.GetLine(statements[leaving].Span.End) < _file.GetLine(first.Span.Start);
        TextSpan deleted;
        if (wholeLines)
        {
            int end = lastLine < _file.LineCount ? _file.GetLineSpan(lastLine + 1).Start : lastLineSpan.End;
            deleted = TextSpan.FromBounds(lineStart, end);
        }
        else
        {
            deleted = TextSpan.FromBounds(first.Span.Start, last.Span.End);
        }

        bool several = _file.GetLine(first.Span.Start) != lastLine;
        var fix = new SuggestedFix(
            several ? "Delete the lines that can never run" : "Delete the line that can never run",
            [new TextEdit(Location(deleted), string.Empty)],
            isMachineSafe: wholeLines);
        Report(
            DiagnosticCodes.LineNeverRuns,
            first.Span,
            "This line can never run, because the line above always leaves"
            + (several ? "; the lines after it in this block cannot run either." : "."),
            [Related(statements[leaving].Span, LeavingLabel(statements[leaving]))],
            [fix]);
    }

    private static string LeavingLabel(SyntaxNode statement) => statement.Kind switch
    {
        SyntaxKind.ReturnStatement => "'return' always leaves the function here",
        SyntaxKind.BreakStatement => "'break' always leaves the loop here",
        SyntaxKind.ContinueStatement => "'continue' always goes back to the start of the loop here",
        _ => "every branch of this leaves with 'return', 'break' or 'continue'",
    };
}
