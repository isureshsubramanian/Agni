using Agni.Diagnostics;

namespace Agni.Syntax;

public sealed partial class Parser
{
    private const string FromWord = "from";
    private const string StatusWord = "status";

    private void ParseFailureChoiceMarks(List<SyntaxElement> children)
    {
        if (IsWord(FromWord))
        {
            children.Add(new SyntaxNode(SyntaxKind.ChoiceFrom, [Take(), ParseType()]));
        }

        if (IsWord(StatusWord))
        {
            var status = new List<SyntaxElement> { Take() };
            if (Kind is TokenKind.Plus or TokenKind.Minus)
            {
                status.Add(Take());
            }

            if (Kind is TokenKind.IntegerLiteral or TokenKind.FloatLiteral)
            {
                status.Add(Take());
            }

            if (Kind is TokenKind.TextLiteral or TokenKind.TextStart)
            {
                status.Add(ParseText());
            }

            children.Add(new SyntaxNode(SyntaxKind.ChoiceStatus, status));
        }
    }

    private void SkipMisplacedCaseMarks(List<SyntaxElement> children)
    {
        if (IsWord(FromWord) || IsWord(StatusWord))
        {
            children.Add(SkipRestOfLine(
                DiagnosticCodes.UnexpectedToken,
                $"{DescribeCurrent()} cannot stand here. A case has each mark once, and 'from Type' comes before 'status 404 \"text\"'; 'json \"name\"' goes before or after both."));
        }
    }

    private bool IsCaseMarkOnItsOwnLine() =>
        (IsWord(FromWord) && PeekKind(1) == TokenKind.TypeName) || (IsWord(StatusWord) && PeekKind(1) == TokenKind.IntegerLiteral);

    private SyntaxNode SkipCaseMarkOnItsOwnLine() => SkipRestOfLine(
        DiagnosticCodes.UnexpectedToken,
        $"{DescribeCurrent()} belongs to a case, so it goes on the line of its case, as in 'Failed(problem: Text) from Text'.");
}
