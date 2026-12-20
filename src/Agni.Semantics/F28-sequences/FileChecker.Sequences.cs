using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Stack<(Symbol Symbol, SyntaxNode Loop, SyntaxNode Source)> _sequenceLoopSources = new();

    private AgniType ResolveSequenceType(SyntaxNode reference)
    {
        SyntaxNode[] arguments = [.. new TypeSyntax(reference).Arguments];
        if (arguments.Length != 1)
        {
            string item = arguments.Length == 0 ? "Int" : TextOf(arguments[0]);
            SyntaxNode? list = reference.ChildNode(SyntaxKind.TypeArgumentList);
            TextSpan edit = list?.Span ?? new TextSpan(reference.FirstToken.Span.End, 0);
            ReportSequence(
                DiagnosticCodes.SequenceTypeArguments, edit,
                "'Seq' takes one item type in angle brackets, as in 'Seq<Int>'.",
                "Write one item type", edit, $"<{item}>");
            return AgniType.Error;
        }

        AgniType element = ResolveType(arguments[0]);
        if (element == AgniType.Nothing)
        {
            ReportSequence(
                DiagnosticCodes.SequenceTypeArguments, arguments[0].Span,
                "'Nothing' has no values. Use an item type such as Int or Text in 'Seq'.",
                "Use Int as the item type", arguments[0].Span, "Int");
            return AgniType.Error;
        }

        return BuiltIns.SequenceOf(element);
    }

    private void CheckSequenceHeader(SyntaxNode body, BodyContext context, IReadOnlyList<ParameterSymbol> parameters)
    {
        if (!context.IsSequence)
        {
            return;
        }

        context.HasYield = HasYield(body);
        if (context.HasYield && TreeReader.FirstTokenOf(context.Declaration, TokenKind.AsyncKeyword) is { } asyncKeyword)
        {
            ReportSequence(
                DiagnosticCodes.SequenceWaiting, asyncKeyword.Span,
                "Waiting inside a sequence is not available. Make the function synchronous and wait before calling it.",
                "Remove 'async'", RemovalOf(asyncKeyword), string.Empty);
        }

        foreach (ParameterSymbol parameter in parameters)
        {
            if (parameter.Marker != ParameterMarker.None && parameter.Declaration is { } declaration
                && TreeReader.FirstTokenOf(declaration, TokenKind.MutKeyword, TokenKind.OwnedKeyword) is { } marker)
            {
                ReportSequence(
                    DiagnosticCodes.SequenceParameter, marker.Span,
                    $"A sequence function cannot have a '{TextOf(marker)}' parameter. Use a parameter without this marker.",
                    $"Remove '{TextOf(marker)}'", RemovalOf(marker), string.Empty);
            }
        }
    }

    private static bool HasYield(SyntaxNode node) =>
        node.Kind == SyntaxKind.YieldStatement
        || (node.Kind != SyntaxKind.FunctionExpression && node.ChildNodes().Any(HasYield));

    private void ReportMissingYield(BodyContext context)
    {
        if (context.Declaration.ChildNode(SyntaxKind.ReturnType)?.ChildNode(SyntaxKind.TypeReference) is { } type)
        {
            ReportSequence(
                DiagnosticCodes.SequenceMissingYield, type.Span,
                "A function returning Seq must yield at least one item in its body. Add a 'yield' statement or return a list instead.",
                "Change the result type to List", type.FirstToken.Span, CollectionTypes.ListName);
        }
    }

    private void CheckYield(SyntaxNode statement)
    {
        if (_body is not { } context || _broken.Contains(statement) || context.HeaderBroken && context.ReturnType.IsError)
        {
            return;
        }

        if (!context.IsSequence || _promise is not null)
        {
            context.MisplacedYield = true;
            if (_promise is null && context.IsAsync && !context.IsTest
                && context.Declaration.Kind == SyntaxKind.FunctionDeclaration
                && !TreeReader.Has(context.Declaration, TokenKind.LemmaKeyword)
                && (context.Owner is not null || !string.Equals(context.Name, MainName, StringComparison.Ordinal)))
            {
                ReportSequence(
                    DiagnosticCodes.SequenceWaiting, statement.FirstToken.Span,
                    "Waiting inside a sequence is not available. An 'async' function gives its result with 'return'.",
                    "Write 'return' to give a result", statement.FirstToken.Span, "return");
                return;
            }

            bool canReturn = _promise is null && !context.IsTest && !TreeReader.Has(context.Declaration, TokenKind.LemmaKeyword)
                && context.ReturnType.Kind is not (TypeKind.Nothing or TypeKind.Error);
            ReportSequence(
                DiagnosticCodes.YieldOutsideSequence, statement.FirstToken.Span,
                "'yield' is allowed only in the body of a sequence function returning Seq.",
                canReturn ? "Use 'return' to give a result" : "Remove the 'yield' statement",
                canReturn ? statement.FirstToken.Span : statement.Span, canReturn ? "return" : string.Empty);
            return;
        }

        if (TreeReader.FirstExpression(statement) is not { } value || context.ReturnType.Element is not { } element)
        {
            return;
        }

        AgniType actual = CheckValueOrNothing(value, element);
        int before = _diagnostics.Count;
        if (ExpectType(element, actual, value, $"This sequence yields {element}"))
        {
            return;
        }

        Diagnostic mismatch = _diagnostics[before];
        _diagnostics.RemoveRange(before, _diagnostics.Count - before);
        IReadOnlyList<SuggestedFix> fixes = mismatch.Fixes.Count > 0
            ? mismatch.Fixes
            : [new SuggestedFix("End the sequence here", [new TextEdit(Location(statement.Span), "return")], isMachineSafe: false)];
        Report(DiagnosticCodes.SequenceYieldType, value.Span, mismatch.Message, mismatch.Related, fixes);
    }

    private AgniType CheckSequenceMethod(SyntaxNode call, SyntaxNode callee, SyntaxToken name, SyntaxNode[] arguments, AgniType receiver)
    {
        if (BuiltIns.FindMethod(TextOf(name), receiver) is not { } method)
        {
            ReportSequence(
                DiagnosticCodes.SequenceMethod, name.Span,
                $"A sequence has no '{TextOf(name)}' method. Use 'for' to read its items or '.to_list()' to make a list.",
                "Use 'to_list'", name.Span, BuiltIns.ToListName);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        _symbols[callee] = method;
        _symbols[call] = method;
        if (arguments.Length > 0)
        {
            TextSpan argumentList = call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span;
            ReportSequence(
                DiagnosticCodes.SequenceMethod, argumentList,
                "'.to_list()' takes no arguments. Remove the arguments.",
                "Write '()'", argumentList, "()");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        return method.ReturnType;
    }

    private bool ReportSequencePrinting(SyntaxNode value, AgniType type)
    {
        if (!CollectionTypes.ContainsSequence(type))
        {
            return false;
        }

        string message = "A sequence cannot be printed. Use 'for' to print its items or turn a finite sequence into a list with '.to_list()'.";
        if (type.Kind == TypeKind.Seq)
        {
            ReportSequence(
                DiagnosticCodes.SequencePrinting, value.Span, message, "Turn the sequence into a list",
                value.Span, SequenceAsList(value));
        }
        else
        {
            ReportSequence(
                DiagnosticCodes.SequencePrinting, value.Span, message, "Print a description instead",
                value.Span, "\"contains a sequence\"");
        }

        return true;
    }

    private bool ReportSequenceComparison(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right, AgniType rightType)
    {
        if (leftType.IsError || rightType.IsError
            || (!CollectionTypes.ContainsSequence(leftType) && !CollectionTypes.ContainsSequence(rightType)))
        {
            return false;
        }

        const string message = "Sequences cannot be compared. For finite sequences, use '.to_list()' and compare the lists if their items can be compared.";
        if (leftType.Kind == TypeKind.Seq && rightType.Kind == TypeKind.Seq)
        {
            Report(DiagnosticCodes.SequenceComparison, op.Span, message, fixes:
                [new SuggestedFix("Compare lists of the items", [
                    new TextEdit(Location(left.Span), SequenceAsList(left)),
                    new TextEdit(Location(right.Span), SequenceAsList(right)),
                ], isMachineSafe: false)]);
        }
        else
        {
            ReportSequence(
                DiagnosticCodes.SequenceComparison, op.Span, message, "Replace the comparison with false and review it",
                TextSpan.FromBounds(left.Span.Start, right.Span.End), "false");
        }

        return true;
    }

    private string SequenceAsList(SyntaxNode value) => Converted(value, TextOf(value), BuiltIns.ToListName);

    private bool ReportSequenceLoopChange(SyntaxNode place, Symbol symbol)
    {
        if (_sequenceLoopSources.FirstOrDefault(entry => ReferenceEquals(entry.Symbol, symbol)) is not { Symbol: not null } active)
        {
            return false;
        }

        string copy = "sequence_copy";
        while (_tree.Root.DescendantTokens().Any(token => string.Equals(TextOf(token), copy, StringComparison.Ordinal)))
        {
            copy += "_copy";
        }

        int start = active.Loop.Span.Start;
        TextSpan line = _file.GetLineSpan(_file.GetLine(start));
        string beforeLoop = _file.Text[line.Start..start];
        string indentation = string.IsNullOrWhiteSpace(beforeLoop) ? beforeLoop : new string(' ', _file.GetPosition(start).Column - 1);
        string newline = _file.Text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        Report(DiagnosticCodes.SequenceLoopChange, place.Span,
            $"This loop is reading '{symbol.Name}'. Change it after the loop, or loop over a separate binding.",
            fixes: [new SuggestedFix("Loop over a separate binding",
                [new TextEdit(Location(active.Source.Span), copy),
                 new TextEdit(Location(new TextSpan(start, 0)), $"let {copy} = {symbol.Name}{newline}{indentation}")],
                isMachineSafe: false)]);
        return true;
    }

    private void ReportSequence(DiagnosticCodeInfo code, TextSpan span, string message, string fix, TextSpan edit, string replacement) =>
        Report(code, span, message, fixes: [new SuggestedFix(fix, [new TextEdit(Location(edit), replacement)], isMachineSafe: false)]);

    private sealed partial record BodyContext
    {
        public bool IsSequence => ReturnType.Kind == TypeKind.Seq && !IsTest && Declaration.Kind == SyntaxKind.FunctionDeclaration
            && !TreeReader.Has(Declaration, TokenKind.LemmaKeyword) && (Owner is not null || !string.Equals(Name, MainName, StringComparison.Ordinal));

        public bool HasYield { get; set; }

        public bool MisplacedYield { get; set; }
    }
}
