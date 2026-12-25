using System.Buffers;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly SearchValues<char> StatusLineBreaks = SearchValues.Create("\r\n\v\f\u0085\u2028\u2029");

    internal bool IsWeb { get; init; }

    private void CheckChoiceFailureMarks(DataTypeSymbol choice)
    {
        var conversions = new Dictionary<AgniType, SyntaxNode>();
        bool hasStatus = choice.Cases.Any(made => made.Declaration?.ChildNode(SyntaxKind.ChoiceStatus) is not null);
        foreach (CaseSymbol made in choice.Cases)
        {
            if (made.Declaration?.ChildNode(SyntaxKind.ChoiceFrom) is { } conversion)
            {
                CheckChoiceConversion(choice, made, conversion, conversions);
            }

            if (made.Declaration?.ChildNode(SyntaxKind.ChoiceStatus) is { } status)
            {
                made.HttpStatus = CheckChoiceStatus(status);
            }
            else if (hasStatus && IsWeb)
            {
                Report(FailureChoiceCodes.ChoiceStatusMissing, made.NameSpan, $"Give '{made.Name}' a status because other cases of '{choice.Name}' have one.");
            }
        }
    }

    private void CheckChoiceConversion(DataTypeSymbol choice, CaseSymbol made, SyntaxNode conversion, Dictionary<AgniType, SyntaxNode> conversions)
    {
        SyntaxNode source = conversion.ChildNodes().Single();
        AgniType type = ResolveType(source);
        if (type.IsError || made.Fields.Any(field => field.Type.IsError))
        {
            return;
        }

        if (type == choice.Type)
        {
            Report(FailureChoiceCodes.ChoiceFromSelf, source.Span, $"'{choice.Name}' cannot convert a failure of its own type.");
        }
        else if (made.Fields is not [FieldSymbol field] || field.Type != type)
        {
            Report(FailureChoiceCodes.ChoiceFromField, source.Span, $"'{made.Name} from {type}' needs exactly one field of type {type}.");
        }
        else if (conversions.TryGetValue(type, out SyntaxNode? earlier))
        {
            Report(FailureChoiceCodes.ChoiceFromTwice, source.Span, $"'{choice.Name}' already converts a failure of type {type}.",
                [Related(earlier.Span, "the first conversion is here")]);
        }
        else
        {
            conversions.Add(type, source);
            made.ConvertsFailure = true;
        }
    }

    private ChoiceHttpStatus? CheckChoiceStatus(SyntaxNode status)
    {
        SyntaxToken word = status.FirstToken;
        if (!IsWeb)
        {
            Report(FailureChoiceCodes.ChoiceStatusNeedsWeb, word.Span, "To give a choice case a status, add a [web] section to agni.toml.");
            return null;
        }

        SyntaxToken? number = status.ChildTokens().Skip(1).FirstOrDefault();
        SyntaxNode? message = status.ChildNodes().FirstOrDefault();
        string? text = message is { Kind: SyntaxKind.LiteralExpression } ? message.FirstToken.Token.TextValue : null;
        bool validNumber = number is { Kind: TokenKind.IntegerLiteral, Token.IntegerValue: >= 400 and <= 599 and not (401 or 403) }
            && TextOf(number).Length == 3;
        bool validText = text is not null && text.EnumerateRunes().Count() is >= 1 and <= 200
            && !text.AsSpan().ContainsAny(StatusLineBreaks);
        if (!validNumber)
        {
            Report(FailureChoiceCodes.ChoiceStatusNumber, number?.Span ?? word.Span,
                "After 'status', write a whole number from 400 to 599, except 401 and 403.");
        }

        if (!validText)
        {
            Report(FailureChoiceCodes.ChoiceStatusText, message?.Span ?? word.Span,
                "Write a fixed status text of 1 to 200 characters without line breaks or inserted values.");
        }

        return validNumber && validText ? new ChoiceHttpStatus((int)number!.Token.IntegerValue, text!) : null;
    }
}
