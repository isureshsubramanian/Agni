using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private bool IsAccountsLineStart() =>
        IsWord(AccountWords.Accounts)
        && PeekKind(1) == TokenKind.Name
        && string.Equals(TextOf(TokenAt(_position + 1)), RouteWords.Access, StringComparison.Ordinal)
        && StartsAtColumnOne();

    private bool IsAccountMessageStart() =>
        IsWord(AccountWords.On)
        && PeekKind(1) == TokenKind.Name
        && string.Equals(TextOf(TokenAt(_position + 1)), AccountWords.AccountMessage, StringComparison.Ordinal)
        && StartsAtColumnOne();

    private SyntaxNode ParseAccountsLine()
    {
        int line = _file.GetLine(Current.Span.Start);
        var children = new List<SyntaxElement> { Take(), Take() };
        if (OffRouteLine(line) || Kind != TokenKind.TypeName)
        {
            ReportAccountsLine(line, "After 'accounts access' stands the role that manages people, such as Manager");
            SkipRestOfAccountsLine(line, children);
            return new SyntaxNode(SyntaxKind.AccountsLine, children);
        }

        children.Add(Take());
        if (OffRouteLine(line) || !IsWord(AccountWords.SignUp))
        {
            ReportAccountsLine(line, "After the role stands 'sign_up invited' or 'sign_up open'");
            SkipRestOfAccountsLine(line, children);
            return new SyntaxNode(SyntaxKind.AccountsLine, children);
        }

        children.Add(Take());
        if (OffRouteLine(line) || !(IsWord(AccountWords.Invited) || IsWord(AccountWords.Open)))
        {
            ReportAccountsLine(line, "After 'sign_up' stands invited, when only invited people get an account, or open, when everybody may sign up");
            SkipRestOfAccountsLine(line, children);
            return new SyntaxNode(SyntaxKind.AccountsLine, children);
        }

        children.Add(Take());
        if (!OffRouteLine(line) && IsWord(RouteWords.Needs))
        {
            children.Add(ParseRouteNeeds(line));
        }

        if (!OffRouteLine(line))
        {
            ReportAccountsLine(line, "The accounts line ends after 'sign_up' and its word, or after 'needs'");
            SkipRestOfAccountsLine(line, children);
        }

        return new SyntaxNode(SyntaxKind.AccountsLine, children);
    }

    private void ReportAccountsLine(int line, string wanted) =>
        Report(AccountCodes.AccountsLineWrong, OffRouteLine(line) ? new TextSpan(MissingPosition(), 0) : Current.Span,
            $"{wanted}, as in 'accounts access Manager sign_up invited'; found {DescribeCurrent()}.");

    private void SkipRestOfAccountsLine(int line, List<SyntaxElement> children)
    {
        var skipped = new List<SyntaxElement>();
        while (!OffRouteLine(line))
        {
            skipped.Add(Take());
        }

        children.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
    }

    private SyntaxNode ParseMessageFunction()
    {
        int messageLine = _file.GetLine(Current.Span.Start);
        var lead = new List<SyntaxElement> { new SyntaxNode(SyntaxKind.AccountMessageLine, [Take(), Take()]) };
        if (!OffRouteLine(messageLine))
        {
            Report(AccountCodes.AccountMessageWrong, Current.Span, $"'on account_message' stands alone on its line; found {DescribeCurrent()}.");
            var skipped = new List<SyntaxElement>();
            while (!OffRouteLine(messageLine))
            {
                skipped.Add(Take());
            }

            lead.Add(new SyntaxNode(SyntaxKind.SkippedTokens, skipped));
        }

        if (Kind == TokenKind.NewLine)
        {
            lead.Add(Take());
        }

        if (!StartsFunction() || _file.GetLine(Current.Span.Start) != messageLine + 1)
        {
            Report(AccountCodes.AccountMessageWrong, lead[0].Span,
                "'on account_message' stands on the line directly above the async function that sends the messages of the accounts; "
                + $"here it is followed by {DescribeCurrent()}.");
            return new SyntaxNode(SyntaxKind.SkippedTokens, lead);
        }

        SyntaxToken? pub = TakeIf(TokenKind.PubKeyword);
        SyntaxNode function = ParseFunction(pub);
        return new SyntaxNode(SyntaxKind.FunctionDeclaration, [.. lead, .. function.Children]);
    }
}
