using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private bool IsRouteStart() =>
        Kind == TokenKind.Name
        && PeekKind(1) is TokenKind.TextLiteral or TokenKind.TextStart
        && StartsAtColumnOne()
        && RouteWords.IsMethod(TextOf(Current));

    private string? NearRouteHint()
    {
        if (Kind is not (TokenKind.Name or TokenKind.TypeName) || PeekKind(1) is not (TokenKind.TextLiteral or TokenKind.TextStart))
        {
            return null;
        }

        string word = TextOf(Current).ToLowerInvariant();
        return RouteWords.IsMethod(word) ? $" A route line starts with '{word}' in small letters, at the very start of the line."
            : word is "patch" or "head" or "options" ? " A route line starts with get, post, put or delete."
            : null;
    }

    private SyntaxNode ParseRoutedFunction()
    {
        SyntaxNode line = OwnStatement(ParseRouteLine);
        var lead = new List<SyntaxElement> { line };
        int routeLine = _file.GetLine(line.Span.Start);
        if (Kind == TokenKind.NewLine)
        {
            lead.Add(Take());
        }

        bool followed = StartsFunction();
        if (!followed || _file.GetLine(Current.Span.Start) != routeLine + 1)
        {
            Report(
                DiagnosticCodes.RouteNotAboveFunction,
                line.Span,
                "A route line stands on the line directly above the function that answers it; "
                + (followed ? "here a blank line or a comment comes between them."
                    : IsRouteStart() ? "here another route line follows it. A function answers one route; write a function for each."
                    : $"here it is followed by {DescribeCurrent()}."));
            return new SyntaxNode(SyntaxKind.SkippedTokens, lead);
        }

        SyntaxToken? pub = TakeIf(TokenKind.PubKeyword);
        SyntaxNode function = Kind == TokenKind.LemmaKeyword ? ParseLemma(pub) : ParseFunction(pub);
        return new SyntaxNode(SyntaxKind.FunctionDeclaration, [.. lead, .. function.Children]);
    }

    private bool StartsFunction()
    {
        int at = Kind == TokenKind.PubKeyword ? 1 : 0;
        return PeekKind(at) switch
        {
            TokenKind.FnKeyword => PeekKind(at + 1) != TokenKind.OpenParen,
            TokenKind.AsyncKeyword or TokenKind.LemmaKeyword => true,
            TokenKind.MutKeyword => PeekKind(at + 1) == TokenKind.FnKeyword,
            _ => false,
        };
    }

    private SyntaxNode ParseRouteLine()
    {
        int line = _file.GetLine(Current.Span.Start);
        var children = new List<SyntaxElement> { Take(), ParseText() };
        if (!OffRouteLine(line) && IsWord(RouteWords.Access))
        {
            children.Add(ParseRouteAccess(line));
        }
        else
        {
            Report(
                DiagnosticCodes.RouteLineWrong,
                OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                $"After the address stands 'access' and who may call, as in 'access public'; found {DescribeCurrent()}.");
        }

        if (!OffRouteLine(line) && IsWord(RouteWords.Needs))
        {
            children.Add(ParseRouteNeeds(line));
        }

        if (!OffRouteLine(line) && Kind == TokenKind.WithKeyword)
        {
            children.Add(ParseRouteLimits(line));
        }

        if (!OffRouteLine(line))
        {
            int first = Current.Span.Start;
            var skipped = new List<SyntaxElement>();
            while (!OffRouteLine(line))
            {
                skipped.Add(Take());
            }

            Report(
                DiagnosticCodes.RouteLineWrong,
                TextSpan.FromBounds(first, _lastRealEnd),
                "A route line goes on with 'needs' and then 'with', in this order, and ends there; this part was not understood.");
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
        }

        return new SyntaxNode(SyntaxKind.RouteLine, children);
    }

    private bool OffRouteLine(int line) =>
        Kind is TokenKind.NewLine or TokenKind.EndOfFile || _file.GetLine(Current.Span.Start) != line;

    private SyntaxNode ParseRouteAccess(int line)
    {
        var children = new List<SyntaxElement> { Take() };
        while (true)
        {
            if (OffRouteLine(line))
            {
                Report(
                    DiagnosticCodes.RouteLineWrong,
                    new TextSpan(MissingPosition(), 0),
                    "After 'access' or 'or' stands public, signed_in, a role such as Manager, or key and a key name; the line ends here.");
                break;
            }

            if (IsWord(RouteWords.Key))
            {
                children.Add(Take());
                if (OffRouteLine(line) || Kind != TokenKind.TypeName)
                {
                    Report(DiagnosticCodes.RouteLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span, $"After 'key' stands the name of a key, as in 'key StockFeed'; found {DescribeCurrent()}.");
                    break;
                }

                children.Add(Take());
            }
            else if (Kind == TokenKind.TypeName || IsWord(RouteWords.Public) || IsWord(RouteWords.SignedIn))
            {
                children.Add(Take());
            }
            else
            {
                Report(
                    DiagnosticCodes.RouteLineWrong,
                    Current.Span,
                    $"After 'access' or 'or' stands public, signed_in, a role such as Manager, or key and a key name; found {DescribeCurrent()}.");
                break;
            }

            if (OffRouteLine(line) || Kind != TokenKind.OrKeyword)
            {
                break;
            }

            children.Add(Take());
        }

        return new SyntaxNode(SyntaxKind.RouteAccess, children);
    }

    private SyntaxNode ParseRouteNeeds(int line)
    {
        var children = new List<SyntaxElement> { Take() };
        while (true)
        {
            if (OffRouteLine(line) || Kind != TokenKind.Name)
            {
                Report(DiagnosticCodes.RouteLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span, $"After 'needs' stand fresh and device, split by commas; found {DescribeCurrent()}.");
                break;
            }

            children.Add(Take());
            if (OffRouteLine(line) || Kind != TokenKind.Comma)
            {
                break;
            }

            children.Add(Take());
        }

        return new SyntaxNode(SyntaxKind.RouteNeeds, children);
    }

    private SyntaxNode ParseRouteLimits(int line)
    {
        var children = new List<SyntaxElement> { Take() };
        while (true)
        {
            if (OffRouteLine(line) || Kind != TokenKind.Name || PeekKind(1) != TokenKind.Colon || PeekKind(2) != TokenKind.IntegerLiteral)
            {
                Report(
                    DiagnosticCodes.RouteLineWrong,
                    OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
                    $"After 'with' stand limits written name: number, split by commas, as in 'with body: 10_000_000, seconds: 60'; found {DescribeCurrent()}.");
                break;
            }

            children.Add(new SyntaxNode(SyntaxKind.RouteLimit, [Take(), Take(), Take()]));
            if (OffRouteLine(line) || Kind != TokenKind.Comma)
            {
                break;
            }

            children.Add(Take());
        }

        return new SyntaxNode(SyntaxKind.RouteLimits, children);
    }

    private void ParseParameterSource(List<SyntaxElement> children)
    {
        if (IsWord(RouteWords.Form))
        {
            children.Add(new SyntaxNode(SyntaxKind.ParameterSource, [Take()]));
        }
        else if (IsWord(RouteWords.Header) && PeekKind(1) == TokenKind.TextLiteral)
        {
            children.Add(new SyntaxNode(SyntaxKind.ParameterSource, [Take(), Take()]));
        }
    }
}
