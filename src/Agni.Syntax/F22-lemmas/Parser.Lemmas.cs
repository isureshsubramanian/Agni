using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseLemma(SyntaxToken? pub)
    {
        _reservedDeclared.Clear();
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        children.Add(Take());
        children.Add(ExpectName());
        if (Kind == TokenKind.Less)
        {
            children.Add(ParseGenericParameters());
        }

        children.Add(ParseParameters());
        if (ParseReturnType() is { } returnType)
        {
            Report(
                DiagnosticCodes.LemmaHeader,
                returnType.Span,
                "A lemma gives back nothing: what it proves is its 'ensures' line. Remove the '-> Type'.",
                fix: new SuggestedFix("Remove the '-> Type'", [new TextEdit(new SourceLocation(_file, returnType.Span), string.Empty)], isMachineSafe: false));
            children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, [.. returnType.DescendantTokens()]));
        }

        while (Kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(Kind == TokenKind.DecreasesKeyword
                ? ParseLoopPromise()
                : ParseFunctionPromise());
        }

        if (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace)
        {
            children.Add(Take());
        }

        children.Add(ParseBlock());
        return new SyntaxNode(SyntaxKind.FunctionDeclaration, children);
    }

    private SyntaxNode ParseCalc()
    {
        var children = new List<SyntaxElement> { Take() };
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        children.Add(open);
        if (open.IsMissing)
        {
            return new SyntaxNode(SyntaxKind.CalcStatement, children);
        }

        TakeLineBreaks(children);
        if (Kind != TokenKind.CloseBrace)
        {
            children.Add(ParseBinary(RangeLevel + 1));
            TakeLineBreaks(children);
            while (Kind is TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual
                or TokenKind.Greater or TokenKind.GreaterEqual)
            {
                children.Add(Take());
                TakeLineBreaks(children);
                children.Add(ParseBinary(RangeLevel + 1));
                TakeLineBreaks(children);
            }
        }

        if (Kind != TokenKind.CloseBrace && Kind != TokenKind.EndOfFile)
        {
            children.Add(SkipUntil(
                static kind => kind == TokenKind.CloseBrace,
                DiagnosticCodes.CalcStep,
                $"Unexpected {DescribeCurrent()} in a 'calc' chain; a chain is values joined by '==', '<', '<=', '>' or '>='."));
            TakeLineBreaks(children);
        }

        children.Add(Expect(TokenKind.CloseBrace, open));
        return new SyntaxNode(SyntaxKind.CalcStatement, children);
    }

    private void TakeLineBreaks(List<SyntaxElement> children)
    {
        while (Kind == TokenKind.NewLine)
        {
            children.Add(Take());
        }
    }

    private SyntaxNode ParseHole()
    {
        SyntaxToken first = Take();
        if (Kind == TokenKind.Question && Current.Span.Start == first.Span.End)
        {
            return new SyntaxNode(SyntaxKind.HoleStatement, [first, Take()]);
        }

        Report(
            DiagnosticCodes.HoleSpelling,
            first.Span,
            "A proof hole is written '??', with two question marks; a single '?' passes a missing value or a failure on to the caller.",
            fix: new SuggestedFix("Write '??'", [new TextEdit(new SourceLocation(_file, new TextSpan(first.Span.End, 0)), "?")], isMachineSafe: true));
        var children = new List<SyntaxElement> { first };
        children.AddRange(TakeBalanced());
        return new SyntaxNode(SyntaxKind.HoleStatement, children);
    }
}
