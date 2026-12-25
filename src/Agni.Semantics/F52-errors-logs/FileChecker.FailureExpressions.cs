using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static IEnumerable<CaseSymbol> FailureConversions(AgniType target, AgniType source) =>
        target.Kind == TypeKind.Result && target.Failure?.Kind == TypeKind.Choice && target.Failure.Data is { } choice
            ? choice.Cases.Where(made => made.ConvertsFailure && made.Fields[0].Type == source)
            : [];

    private static bool CanPassOn(AgniType source, AgniType target) =>
        source.Kind == TypeKind.Option ? target.Kind == TypeKind.Option
        : target.Kind == TypeKind.Result && (target.Failure == source.Failure || FailureConversions(target, source.Failure!).Take(2).Count() == 1);

    private bool CanPassFromHere(AgniType source) =>
        (InTransaction && IsTransactionFailure(source)) || (_body is { IsTest: false } body && CanPassOn(source, body.ReturnType));

    private bool CheckFailureConversion(SyntaxNode expression, SyntaxToken mark, AgniType source, AgniType target)
    {
        if (source.Kind != TypeKind.Result)
        {
            return false;
        }

        CaseSymbol[] conversions = [.. FailureConversions(target, source.Failure!).Take(2)];
        if (conversions is [CaseSymbol made])
        {
            _symbols[expression] = made;
        }
        else if (conversions.Length > 1)
        {
            Report(FailureChoiceCodes.ChoiceFromTwice, mark.Span, $"'{target.Failure}' has more than one 'from' case for {source.Failure}.");
        }

        return conversions.Length != 0;
    }

    private static bool IsMadeByAgni(AgniType failure) => failure == BuiltInTypes.DatabaseError || BuiltInTypes.IsJson(failure);

    private string ConversionHelp(AgniType source, AgniType target)
    {
        if (source.Kind == TypeKind.Option)
        {
            return IsMadeByAgni(target.Failure!) ? string.Empty : " To pass on a failure instead, write '.or_err(problem)?'.";
        }

        string from = $"'from {ShownType(source.Failure!)}'";
        return target.Failure!.Kind == TypeKind.Choice
            ? $" Give a case of {ShownType(target.Failure)} {from}, and '?' turns the failure into that case."
            : $" '?' turns one failure type into another only into a choice with a case marked {from}.";
    }

    private AgniType CheckOrErr(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, AgniType option, AgniType? expected)
    {
        if (arguments.Length != 1)
        {
            Report(DiagnosticCodes.WrongArgumentCount, call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'.or_err(problem)' takes one argument, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (TreeReader.FirstExpression(arguments[0]) is not { } problem)
        {
            return AgniType.Error;
        }

        var argument = new ArgumentSyntax(arguments[0]);
        RejectFieldMarker(argument);
        CheckArgumentLabel(arguments[0], BuiltIns.OrErr.Parameters[0], BuiltIns.OrErr);

        AgniType? expectedFailure = expected is { Kind: TypeKind.Result } ? expected.Failure : null;
        AgniType failure = CheckValue(problem, expectedFailure);
        if (failure.IsError || (expectedFailure is not null && !ExpectType(expectedFailure, failure, problem, $"'.or_err' here needs a failure of type {ShownType(expectedFailure)}")))
        {
            return AgniType.Error;
        }

        _symbols[call] = BuiltIns.OrErr;
        _symbols[callee] = BuiltIns.OrErr;
        return BuiltInTypes.ResultOf(option.Element!, expectedFailure ?? failure);
    }
}
