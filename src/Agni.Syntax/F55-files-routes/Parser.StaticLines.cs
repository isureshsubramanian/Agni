using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private bool IsStaticLineStart() =>
        Kind == TokenKind.Name
        && TextOf(Current) == FileRouteWords.Static
        && PeekKind(1) is TokenKind.TextLiteral or TokenKind.TextStart
        && StartsAtColumnOne();

    private SyntaxNode ParseStaticLine()
    {
        int line = _file.GetLine(Current.Span.Start);
        var children = new List<SyntaxElement> { Take(), ParseText() };
        if (OffRouteLine(line) || !IsWord(FileRouteWords.At) || PeekKind(1) is not (TokenKind.TextLiteral or TokenKind.TextStart))
        {
            Report(FileRouteCodes.StaticLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                $"After the folder stands 'at' and the address of its files, as in static \"site\" at \"/app\" access public; found {DescribeCurrent()}.");
            SkipRestOfStaticLine(line, children);
            return new SyntaxNode(SyntaxKind.StaticLine, children);
        }

        children.Add(Take());
        children.Add(ParseText());
        if (!OffRouteLine(line) && IsWord(RouteWords.Access))
        {
            children.Add(ParseRouteAccess(line));
        }
        else
        {
            Report(FileRouteCodes.StaticLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                $"After the address stands 'access' and who may read the files, as in 'access public'; found {DescribeCurrent()}.");
        }

        SkipRestOfStaticLine(line, children);
        return new SyntaxNode(SyntaxKind.StaticLine, children);
    }

    private void SkipRestOfStaticLine(int line, List<SyntaxElement> children)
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

        Report(FileRouteCodes.StaticLineWrong, TextSpan.FromBounds(first, _lastRealEnd),
            "A static line names a folder, 'at' an address and 'access' who may read the files, and ends there; this part was not understood.");
        children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
    }
}
