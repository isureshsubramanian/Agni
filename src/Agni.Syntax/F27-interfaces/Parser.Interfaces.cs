using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private SyntaxNode ParseInterface(SyntaxToken? pub)
    {
        var children = new List<SyntaxElement>();
        if (pub is not null)
        {
            children.Add(pub);
        }

        children.Add(Take());
        if (!TryTakeReservedWordAsName(children, "an interface", TokenKind.OpenBrace, TokenKind.NewLine))
        {
            children.Add(ExpectName());
        }

        if (Kind is TokenKind.Less or TokenKind.Colon)
        {
            var skipped = TakeBalanced(stopAtOpenBrace: true);
            children.Add(InvalidInterfaceSyntax(
                skipped, DiagnosticCodes.InterfaceHeader,
                "An interface has a name followed by its body.",
                "Remove the type parameters or interface list"));
        }

        TakeLineBeforeBrace(children);
        children.Add(Kind == TokenKind.OpenBrace ? OwnStatement(ParseInterfaceBody) : ParseInterfaceBody());
        return new SyntaxNode(SyntaxKind.InterfaceDeclaration, children);
    }

    private SyntaxNode ParseInterfaceBody()
    {
        SyntaxToken open = Expect(TokenKind.OpenBrace);
        var children = new List<SyntaxElement> { open };
        if (open.IsMissing)
        {
            return new SyntaxNode(SyntaxKind.InterfaceBody, children);
        }

        bool? hasClosingBrace = null;
        while (Kind != TokenKind.CloseBrace)
        {
            if (Kind == TokenKind.NewLine)
            {
                children.Add(Take());
                continue;
            }

            if (Kind == TokenKind.EndOfFile
                || (IsItemStart() && StartsAtColumnOne() && !(hasClosingBrace ??= HasInterfaceClosingBrace())))
            {
                children.Add(Missing(TokenKind.CloseBrace, open));
                return new SyntaxNode(SyntaxKind.InterfaceBody, children);
            }

            OwnStatement(() => AtStatementStart(() =>
            {
                if (IsInterfaceFunctionStart())
                {
                    children.Add(ParseInterfaceMember());
                    if (IsInterfaceFunctionStart())
                    {
                        ReportSecondDeclarationOnLine();
                    }
                    else if (!AtEndOfStatement && !NextTokenOnNewLine())
                    {
                        children.Add(SkipInvalidInterfaceMember());
                    }
                }
                else
                {
                    children.Add(SkipInvalidInterfaceMember());
                }

                return true;
            }));
        }

        children.Add(Take());
        return new SyntaxNode(SyntaxKind.InterfaceBody, children);
    }

    private bool HasInterfaceClosingBrace()
    {
        int depth = 0;
        for (int i = _position; ; i++)
        {
            switch (TokenAt(i).Kind)
            {
                case TokenKind.EndOfFile:
                    return false;
                case TokenKind.OpenBrace:
                    depth++;
                    break;
                case TokenKind.CloseBrace:
                    if (depth == 0)
                    {
                        return true;
                    }

                    depth--;
                    break;
            }
        }
    }

    private bool IsInterfaceFunctionStart() =>
        Kind == TokenKind.FnKeyword && PeekKind(1) != TokenKind.OpenParen
        || (Kind is TokenKind.MutKeyword or TokenKind.AsyncKeyword && PeekKind(1) == TokenKind.FnKeyword)
        || (Kind == TokenKind.AsyncKeyword && PeekKind(1) == TokenKind.MutKeyword && PeekKind(2) == TokenKind.FnKeyword);

    private SyntaxNode ParseInterfaceMember()
    {
        bool isAsync = Kind == TokenKind.AsyncKeyword;
        if (isAsync)
        {
            TextSpan span = Current.Span;
            Report(DiagnosticCodes.InterfaceMemberExpected, span,
                "An interface member cannot start with 'async'.",
                fix: new SuggestedFix("Remove 'async'", [new TextEdit(new SourceLocation(_file, span), string.Empty)], false));
        }

        List<SyntaxElement> children = ParseFunctionHeader(null, isInterfaceMember: true);
        if (isAsync)
        {
            children[0] = new SyntaxNode(SyntaxKind.SkippedTokens, [children[0]]);
        }

        TakeLineBeforeBrace(children);
        if (Kind == TokenKind.OpenBrace)
        {
            List<SyntaxElement> body = SkipInterfaceMemberBody();
            children.Add(InvalidInterfaceSyntax(body, DiagnosticCodes.InterfaceMemberBody,
                "An interface member is a function header without a body.", "Remove the body"));
        }

        return new SyntaxNode(SyntaxKind.InterfaceMember, children);
    }

    private List<SyntaxElement> SkipInterfaceMemberBody()
    {
        var tokens = new List<SyntaxElement> { Take() };
        int depth = 1;
        while (Kind != TokenKind.EndOfFile && !(depth == 1 && IsItemStart() && NextTokenOnNewLine()))
        {
            switch (Kind)
            {
                case TokenKind.OpenBrace:
                    depth++;
                    break;
                case TokenKind.CloseBrace:
                    depth--;
                    break;
            }

            tokens.Add(Take());
            if (depth == 0)
            {
                break;
            }
        }

        return tokens;
    }

    private SyntaxNode SkipInvalidInterfaceMember()
    {
        string message = $"Expected 'fn' or 'mut fn' inside the interface, followed by a function header; found {DescribeCurrent()}.";
        var skipped = TakeBalanced();
        while (Kind is TokenKind.CloseParen or TokenKind.CloseBracket)
        {
            skipped.Add(Take());
            skipped.AddRange(TakeBalanced());
        }

        return InvalidInterfaceSyntax(skipped, DiagnosticCodes.InterfaceMemberExpected, message, "Remove this line");
    }

    private SyntaxNode InvalidInterfaceSyntax(
        List<SyntaxElement> skipped, DiagnosticCodeInfo code, string message, string fix)
    {
        SyntaxToken first = skipped[0].FirstToken;
        if (first.Kind != TokenKind.Unknown && !first.Token.IsMalformed)
        {
            var removal = TextSpan.FromBounds(first.Span.Start, skipped[^1].Span.End);
            Report(code, first.Span, message,
                fix: new SuggestedFix(fix, [new TextEdit(new SourceLocation(_file, removal), string.Empty)], false));
        }

        return new SyntaxNode(SyntaxKind.SkippedTokens, skipped);
    }

    private SyntaxNode ParseProvidedInterfaces()
    {
        var children = new List<SyntaxElement> { Take(), ParseProvidedInterface() };
        while (Kind == TokenKind.Comma || (Kind is TokenKind.Name or TokenKind.TypeName && !NextTokenOnNewLine()))
        {
            children.Add(Expect(TokenKind.Comma));
            if (Kind is TokenKind.OpenBrace or TokenKind.EndOfFile)
            {
                break;
            }

            children.Add(ParseProvidedInterface());
        }

        return new SyntaxNode(SyntaxKind.ProvidedInterfaces, children);
    }

    private SyntaxNode ParseProvidedInterface()
    {
        SyntaxNode type = ParseType();
        bool qualified = type.Children.Count == 3 && type.Children[0] is SyntaxToken { Kind: TokenKind.Name }
            && type.Children[1] is SyntaxToken { Kind: TokenKind.Dot } && type.Children[2] is SyntaxToken { Kind: TokenKind.TypeName or TokenKind.Name };
        if (type.Children.Count > 1 && !qualified && !SyntaxFacts.HasErrors(type))
        {
            bool hasName = type.FirstToken.Kind is TokenKind.Name or TokenKind.TypeName;
            TextSpan span = hasName ? TextSpan.FromBounds(type.Children[1].Span.Start, type.Span.End) : type.Span;
            string replacement = hasName ? string.Empty : "InterfaceName";
            Report(DiagnosticCodes.ProvidedInterfaceName, span,
                "A record lists each interface by its name alone.",
                fix: new SuggestedFix("Write just the interface name", [new TextEdit(new SourceLocation(_file, span), replacement)], false));
            return new SyntaxNode(SyntaxKind.SkippedTokens, [type]);
        }

        return type;
    }
}
