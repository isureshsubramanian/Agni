using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private bool IsTableLineStart() =>
        (Kind == TokenKind.OwnedKeyword || (Kind == TokenKind.Name && TextOf(Current) == TableWords.Shared))
        && PeekKind(1) is TokenKind.TextLiteral or TokenKind.TextStart
        && StartsAtColumnOne();

    private SyntaxNode ParseTableLine()
    {
        int line = _file.GetLine(Current.Span.Start);
        SyntaxToken word = Take();
        bool owned = word.Kind == TokenKind.OwnedKeyword;
        var children = new List<SyntaxElement> { word };
        if (Kind != TokenKind.TextLiteral)
        {
            Report(TableLineCodes.TableLineWrong, Current.Span,
                $"After '{(owned ? TableWords.Owned : TableWords.Shared)}' stands the {(owned ? "table and its owner column" : "table")} as plain text, as in {(owned ? "owned \"orders.customer_id\"" : "shared \"item\"")}; found {DescribeCurrent()}.");
            children.Add(ParseText());
            SkipRestOfTableLine(line, children, null);
            return new SyntaxNode(SyntaxKind.TableLine, children);
        }

        children.Add(Take());
        if (owned && !OffRouteLine(line) && IsWord(TableWords.Through))
        {
            var through = new List<SyntaxElement> { Take() };
            if (OffRouteLine(line) || Kind != TokenKind.TextLiteral)
            {
                Report(TableLineCodes.TableLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                    $"After 'through' stands the parent table and the column the foreign key points to, as in through \"orders.id\"; found {DescribeCurrent()}.");
                through.Add(SyntaxToken.Missing(TokenKind.TextLiteral, MissingPosition()));
            }
            else
            {
                through.Add(Take());
            }

            children.Add(new SyntaxNode(SyntaxKind.TableThrough, through));
        }
        else if (owned)
        {
            string? previous = null;
            while (!OffRouteLine(line) && IsWord(TableWords.Also))
            {
                SyntaxNode? also = ParseTableAlso(line, previous);
                if (also is null)
                {
                    break;
                }

                previous = TextOf(((SyntaxToken)also.Children[1]).Token);
                children.Add(also);
            }
        }

        SkipRestOfTableLine(line, children, owned
            ? "An owned line goes on with 'also read' and then 'also change', each followed by roles split by commas, or with 'through' and the parent; this part was not understood."
            : "A shared line names one table and ends there; this part was not understood.");
        return new SyntaxNode(SyntaxKind.TableLine, children);
    }

    private SyntaxNode? ParseTableAlso(int line, string? previous)
    {
        var children = new List<SyntaxElement> { Take() };
        string? what = !OffRouteLine(line) && Kind == TokenKind.Name ? TextOf(Current) : null;
        if (what is not (TableWords.Read or TableWords.Change) || (previous is not null && (previous == what || previous == TableWords.Change)))
        {
            Report(TableLineCodes.TableLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                what is TableWords.Read or TableWords.Change
                    ? "Write 'also read' before 'also change', and each once."
                    : $"After 'also' stands read or change, as in also read Staff; found {DescribeCurrent()}.");
            return null;
        }

        children.Add(Take());
        while (true)
        {
            if (OffRouteLine(line) || Kind != TokenKind.TypeName)
            {
                Report(TableLineCodes.TableLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                    $"After 'also {what}' stand roles such as Staff, split by commas; found {DescribeCurrent()}.");
                break;
            }

            children.Add(Take());
            if (OffRouteLine(line) || Kind != TokenKind.Comma)
            {
                break;
            }

            children.Add(Take());
        }

        return new SyntaxNode(SyntaxKind.TableAlso, children);
    }

    private void SkipRestOfTableLine(int line, List<SyntaxElement> children, string? message)
    {
        if (OffRouteLine(line))
        {
            return;
        }

        int first = Current.Span.Start;
        var skipped = new List<SyntaxElement>();
        while (!OffRouteLine(line))
        {
            skipped.Add(Take());
        }

        if (message is not null)
        {
            Report(TableLineCodes.TableLineWrong, TextSpan.FromBounds(first, _lastRealEnd), message);
        }

        children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
    }
}
