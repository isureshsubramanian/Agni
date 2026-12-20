using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseForeign(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
            ReportNotYetSupported(pub, "Sharing a 'foreign' block with other files ('pub') is");
        }

        children.Add(Take());
        if (Kind is not (TokenKind.TextLiteral or TokenKind.TextStart) && KindLaterOnLine(kind => kind is TokenKind.TextLiteral or TokenKind.TextStart))
        {
            ReportForeignNeedsTypeName();
            children.Add(SkipUntil(kind => kind is TokenKind.TextLiteral or TokenKind.TextStart, DiagnosticCodes.UnexpectedToken, string.Empty));
        }

        children.Add(ParseForeignTypeName());
        if (Kind != TokenKind.OpenBrace && Kind != TokenKind.NewLine && KindLaterOnLine(kind => kind == TokenKind.OpenBrace))
        {
            children.Add(SkipUntil(
                kind => kind == TokenKind.OpenBrace,
                DiagnosticCodes.UnexpectedToken,
                $"Unexpected {DescribeCurrent()} after the .NET type's name; the bindings in '{{ }}' come next."));
        }

        if (Kind != TokenKind.OpenBrace)
        {
            SyntaxToken missingOpen = Missing(TokenKind.OpenBrace, null);
            children.Add(missingOpen);
            children.AddRange(TakeBalanced());
            if (BindingLinesFollow())
            {
                children.Add(OwnStatement(() => ParseForeignBodyAfter(missingOpen)));
            }

            return new SyntaxNode(SyntaxKind.ForeignDeclaration, children);
        }

        children.Add(OwnStatement(ParseForeignBody));
        return new SyntaxNode(SyntaxKind.ForeignDeclaration, children);
    }

    private SyntaxElement ParseForeignTypeName()
    {
        if (Kind == TokenKind.TextLiteral)
        {
            return ParseText();
        }

        if (Kind == TokenKind.TextStart)
        {
            SyntaxNode text = ParseText();
            Report(
                DiagnosticCodes.ForeignNeedsTypeName,
                text.Span,
                "The .NET type's name after 'foreign' is plain text; it cannot insert values with '{ }'.");
            return text;
        }

        int position = ReportForeignNeedsTypeName();
        return SyntaxToken.Missing(TokenKind.TextLiteral, position);
    }

    private int ReportForeignNeedsTypeName()
    {
        int position = MissingPosition();
        Report(
            DiagnosticCodes.ForeignNeedsTypeName,
            new TextSpan(position, 0),
            $"'foreign' is followed by the full name of a .NET type in double quotes, as in foreign \"System.Math\"; found {DescribeCurrent()}.");
        return position;
    }

    private bool BindingLinesFollow()
    {
        int i = 0;
        while (PeekKind(i) == TokenKind.NewLine)
        {
            i++;
        }

        if (i == 0 || PeekKind(i) is not (TokenKind.FnKeyword or TokenKind.AsyncKeyword or TokenKind.PubKeyword or TokenKind.MutKeyword or TokenKind.TypeKeyword))
        {
            return false;
        }

        int start = TokenAt(_position + i).Span.Start;
        return start > 0 && _file.Text[start - 1] is not '\n';
    }

    private SyntaxNode ParseForeignBody() => ParseForeignBodyAfter(Take());

    private SyntaxNode ParseForeignBodyAfter(SyntaxToken open)
    {
        var children = new List<SyntaxElement> { open };
        while (true)
        {
            if (Kind == TokenKind.CloseBrace)
            {
                children.Add(Take());
                break;
            }

            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            if (Kind == TokenKind.TypeKeyword && PeekKind(2) != TokenKind.Equal)
            {
                OwnStatement(() =>
                {
                    var declaration = new List<SyntaxElement> { Take(), Expect(TokenKind.TypeName) };
                    if (Kind == TokenKind.Less)
                    {
                        declaration.Add(ParseGenericParameters());
                    }

                    children.Add(new SyntaxNode(SyntaxKind.ForeignObjectDeclaration, declaration));
                    if (!AtEndOfStatement)
                    {
                        children.Add(SkipRestOfLine(DiagnosticCodes.ForeignOnlyFunctionLines,
                            "An opaque declaration ends after its name and any type parameters."));
                    }
                });
                continue;
            }

            if (StartsAtColumnOne() && IsItemStart() && Kind != TokenKind.UseKeyword)
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                break;
            }

            if (Kind is TokenKind.FnKeyword or TokenKind.AsyncKeyword
                || (Kind is TokenKind.PubKeyword or TokenKind.MutKeyword && PeekKind(1) is TokenKind.FnKeyword or TokenKind.AsyncKeyword))
            {
                OwnStatement(() =>
                {
                    children.Add(ParseBindingHeader());
                    ReportSecondDeclarationOnLine();
                    if (!AtEndOfStatement && !IsItemStart())
                    {
                        children.Add(SkipRestOfLine(
                            DiagnosticCodes.ForeignOnlyFunctionLines,
                            $"A binding ends at the end of its line; found {DescribeCurrent()}."));
                    }
                });
                continue;
            }

            if (Kind == TokenKind.EndOfFile || (IsItemStart() && Kind != TokenKind.UseKeyword))
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                break;
            }

            children.Add(OwnStatement(() => SkipRestOfLine(
                DiagnosticCodes.ForeignOnlyFunctionLines,
                $"Only 'type' and 'fn' binding lines stand inside a 'foreign' block; found {DescribeCurrent()}.{(Kind is TokenKind.Name or TokenKind.TypeName && CloseWord(TextOf(Current), ["fn"]) is not null ? " Did you mean 'fn'?" : string.Empty)}")));
        }

        return new SyntaxNode(SyntaxKind.Block, children);
    }

    private bool StartsAtColumnOne() => Current.Span.Start == 0 || _file.Text[Current.Span.Start - 1] == '\n';

    private SyntaxNode ParseBindingHeader()
    {
        var children = new List<SyntaxElement>();
        if (Kind == TokenKind.PubKeyword)
        {
            SyntaxToken pub = Take();
            ReportNotYetSupported(pub, "Sharing a binding with other files ('pub') is");
            children.Add(pub);
        }

        if (Kind == TokenKind.AsyncKeyword)
        {
            children.Add(Take());
        }

        if (Kind == TokenKind.MutKeyword)
        {
            children.Add(Take());
        }

        children.Add(Expect(TokenKind.FnKeyword));
        children.Add(ExpectName());
        if (Kind == TokenKind.Less)
        {
            children.Add(ParseGenericParameters());
        }

        children.Add(ParseParameters());
        if (ParseReturnType() is { } returnType)
        {
            children.Add(returnType);
        }

        while (Kind is TokenKind.RequiresKeyword or TokenKind.EnsuresKeyword or TokenKind.DecreasesKeyword)
        {
            children.Add(ParseBindingPromise());
        }

        if (Kind == TokenKind.OpenBrace || (Kind == TokenKind.NewLine && PeekKind(1) == TokenKind.OpenBrace))
        {
            int removeFrom = _lastRealEnd;
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
            }

            SyntaxNode block = ParseBlock();
            children.Add(block);
            var removal = TextSpan.FromBounds(removeFrom, Math.Max(removeFrom, block.Span.End));
            Report(
                DiagnosticCodes.ForeignFunctionHasBody,
                block.Span,
                "A binding inside a 'foreign' block describes a .NET method that already exists, so it has no block of its own.",
                fix: new SuggestedFix("Remove the block", [new TextEdit(new SourceLocation(_file, removal), string.Empty)], isMachineSafe: true));
        }

        return new SyntaxNode(SyntaxKind.FunctionDeclaration, children);
    }
}
