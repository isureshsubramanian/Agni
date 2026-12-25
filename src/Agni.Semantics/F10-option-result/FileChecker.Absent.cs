using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType? _expected;

    private IReadOnlyList<RelatedLocation>? RelatedTo(Symbol symbol, string label) =>
        symbol.Declaration is null ? null : [Related(symbol, label)];

    private AgniType? TakeExpected()
    {
        AgniType? expected = _expected;
        _expected = null;
        return expected;
    }

    private AgniType CheckValue(SyntaxNode expression, AgniType? expected) => WithExpected(expected, () => CheckValue(expression));

    private AgniType CheckValueOrNothing(SyntaxNode expression, AgniType? expected) =>
        WithExpected(expected, () => CheckValueOrNothing(expression));

    private AgniType CheckExpression(SyntaxNode expression, AgniType? expected) => WithExpected(expected, () => CheckExpression(expression));

    private AgniType WithExpected(AgniType? expected, Func<AgniType> check)
    {
        AgniType? outer = _expected;
        _expected = expected;
        try
        {
            return check();
        }
        finally
        {
            _expected = outer;
        }
    }

    private static bool IsAbsentOrFailure(AgniType type) => type.Kind is TypeKind.Option or TypeKind.Result;

    private AgniType ResolveResultType(SyntaxNode typeReference)
    {
        SyntaxNode[] arguments = [.. new TypeSyntax(typeReference).Arguments];
        if (arguments.Length != 2)
        {
            string written = arguments.Length == 0 ? "no types" : arguments.Length == 1 ? "one type" : $"{arguments.Length} types";
            Report(
                DiagnosticCodes.ResultTypeShape,
                typeReference.Span,
                $"'Result' is written with two types, what a success gives and what a failure gives, as in 'Result<Int, Text>'; here it has {written}.");
            foreach (SyntaxNode argument in arguments)
            {
                ResolveType(argument);
            }

            return AgniType.Error;
        }

        AgniType success = ResolveType(arguments[0]);
        AgniType failure = ResolveType(arguments[1]);
        if (failure.Kind == TypeKind.Nothing)
        {
            Report(
                DiagnosticCodes.ResultTypeShape,
                arguments[1].Span,
                "A failure always carries a value saying what went wrong, so the failure type of a 'Result' cannot be Nothing. Use a type such as Text, or a choice that lists the ways it can fail.");
            return AgniType.Error;
        }

        return BuiltInTypes.ResultOf(success, failure);
    }

    private AgniType MayBeAbsentType(SyntaxNode typeReference, AgniType inner)
    {
        if (inner.Kind == TypeKind.Nothing)
        {
            Report(
                DiagnosticCodes.NothingIsNotAValueType,
                typeReference.Span,
                "'Nothing?' cannot be written: Nothing has no value, so there is no value to be absent. Use Bool for 'yes or no', or remove it.");
            return AgniType.Error;
        }

        return BuiltInTypes.OptionOf(inner);
    }

    private AgniType CheckBareBuiltInCase(SyntaxNode expression, SyntaxToken token, AgniType? expected)
    {
        string name = TextOf(token);
        if (name != BuiltInTypes.None)
        {
            string message = name switch
            {
                BuiltInTypes.Some => "'Some' holds a value, so it is written with it: Some(x).",
                BuiltInTypes.Ok => "'Ok' is written with brackets: Ok(x) for a success that gives x, or Ok() for a success that gives nothing back.",
                _ => "'Err' holds the failure, so it is written with it: Err(e).",
            };
            bool okWithoutValue = name == BuiltInTypes.Ok && expected is { Kind: TypeKind.Result, Element.Kind: TypeKind.Nothing };
            SuggestedFix[]? fixes = okWithoutValue
                ? [new SuggestedFix("Write 'Ok()'", [new TextEdit(Location(new TextSpan(token.Span.End, 0)), "()")], isMachineSafe: true)]
                : null;
            Report(DiagnosticCodes.FieldsNotGiven, token.Span, message, fixes: fixes);
            return AgniType.Error;
        }

        if (expected is null)
        {
            Report(
                DiagnosticCodes.CaseTypeNotKnown,
                token.Span,
                "Agni cannot tell here what kind of value is absent. "
                    + MissingContextAdvice("Write the type where the value is kept, as in 'let found: Int? = None'.", BuiltInTypes.None, BuiltInTypes.OptionOf(AgniType.IntType)));
            return AgniType.Error;
        }

        if (expected.IsError)
        {
            return AgniType.Error;
        }

        if (expected.Kind != TypeKind.Option)
        {
            Report(
                DiagnosticCodes.TypeMismatch,
                token.Span,
                $"'None' is an absent value, but {expected} is expected here, and {WithArticle(expected)} is never absent. " + (expected.Kind == TypeKind.Function
                    ? "A function value cannot be absent yet."
                    : $"To let it be absent, give it the type '{expected}?'."));
            return AgniType.Error;
        }

        _symbols[expression] = expected.Data!.FindCase(BuiltInTypes.None)!;
        return expected;
    }

    private AgniType CheckBuiltInConstruction(SyntaxNode call, SyntaxNode callee, string name, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expected)
    {
        if (name == BuiltInTypes.None)
        {
            Report(
                DiagnosticCodes.FieldsNotGiven,
                (argumentList ?? call).Span,
                "'None' holds no value, so it is written without brackets: None.",
                fixes: argumentList is null ? null : [new SuggestedFix("Remove the brackets", [new TextEdit(Location(argumentList.Span), string.Empty)], isMachineSafe: arguments.Length == 0)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (arguments.Any(a => !ReportCaseLabel(name, a)))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        foreach (SyntaxNode argument in arguments)
        {
            RejectFieldMarker(new ArgumentSyntax(argument));
        }

        return name == BuiltInTypes.Some
            ? CheckSome(call, callee, arguments, argumentList, expected)
            : CheckOkOrErr(call, callee, name, arguments, argumentList, expected);
    }

    private bool ReportCaseLabel(string name, SyntaxNode argument)
    {
        SyntaxToken? label = argument.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);
        SyntaxToken? colon = argument.ChildToken(TokenKind.Colon);
        if (label is null || colon is null || label.IsMissing || TreeReader.FirstExpression(argument) is not { } value)
        {
            return true;
        }

        Report(
            DiagnosticCodes.FieldsNotGiven,
            label.Span,
            $"The value inside '{name}' has no name; write it without one: {name}({TextOf(value)}).",
            fixes: [new SuggestedFix("Remove the name", [new TextEdit(Location(TextSpan.FromBounds(label.Span.Start, value.Span.Start)), string.Empty)], isMachineSafe: true)]);
        return false;
    }

    private AgniType CheckSome(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expected)
    {
        if (arguments.Length != 1)
        {
            Report(
                DiagnosticCodes.FieldsNotGiven,
                (argumentList ?? call).Span,
                $"'Some' holds exactly one value, as in Some(x); this gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        SyntaxNode? value = TreeReader.FirstExpression(arguments[0]);
        AgniType? element = expected is { Kind: TypeKind.Option } ? expected.Element : null;
        AgniType type = value is null ? AgniType.Error : CheckValue(value, element);
        if (value is null || type.IsError || (expected is not null && expected.IsError))
        {
            return AgniType.Error;
        }

        AgniType made = BuiltInTypes.OptionOf(type);
        if (element is not null)
        {
            if (!ExpectType(element, type, value, $"This {expected} holds {WithArticle(element)}"))
            {
                return AgniType.Error;
            }

            made = expected!;
        }

        CaseSymbol some = made.Data!.FindCase(BuiltInTypes.Some)!;
        _symbols[call] = some;
        _symbols[callee] = some;
        return made;
    }

    private AgniType CheckOkOrErr(SyntaxNode call, SyntaxNode callee, string name, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expected)
    {
        bool isOk = name == BuiltInTypes.Ok;
        if (expected is null || expected.IsError || expected.Kind != TypeKind.Result)
        {
            if (expected is null)
            {
                string writtenCall = argumentList is not null && !TextOf(argumentList).Contains('\n', StringComparison.Ordinal)
                    ? name + TextOf(argumentList)
                    : isOk ? "Ok(5)" : "Err(\"too big\")";
                Report(
                    DiagnosticCodes.CaseTypeNotKnown,
                    callee.Span,
                    isOk
                        ? "Agni cannot tell here how this Result could fail. "
                            + MissingContextAdvice("Write the type where the value is kept, as in 'let answer: Result<Int, Text> = Ok(5)'.", writtenCall, BuiltInTypes.ResultOf(AgniType.IntType, AgniType.Text))
                        : "Agni cannot tell here what a success of this Result gives. "
                            + MissingContextAdvice("Write the type where the value is kept, as in 'let answer: Result<Int, Text> = Err(\"too big\")'.", writtenCall, BuiltInTypes.ResultOf(AgniType.IntType, AgniType.Text)));
            }
            else if (!expected.IsError)
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    callee.Span,
                    $"'{name}(...)' makes a Result, but {expected} is expected here.");
            }

            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        AgniType slot = isOk ? expected.Element! : expected.Failure!;
        CaseSymbol made = expected.Data!.FindCase(name)!;
        if (slot.Kind == TypeKind.Nothing)
        {
            if (arguments.Length != 0)
            {
                Report(
                    DiagnosticCodes.FieldsNotGiven,
                    (argumentList ?? call).Span,
                    $"A success of {expected} gives nothing back, so it is written Ok().",
                    fixes: argumentList is null ? null : [new SuggestedFix("Write 'Ok()'", [new TextEdit(Location(argumentList.Span), "()")], isMachineSafe: false)]);
                CheckArgumentsQuietly(arguments);
                return AgniType.Error;
            }

            if (argumentList is null)
            {
                return AgniType.Error;
            }

            _symbols[call] = made;
            _symbols[callee] = made;
            return expected;
        }

        if (arguments.Length != 1)
        {
            string what = isOk ? $"the success value, {WithArticle(slot)}" : $"the failure, {WithArticle(slot)}";
            Report(
                DiagnosticCodes.FieldsNotGiven,
                (argumentList ?? call).Span,
                $"'{name}' of {expected} holds exactly one value, {what}, as in {name}(x); this gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        SyntaxNode? value = TreeReader.FirstExpression(arguments[0]);
        AgniType type = value is null ? AgniType.Error : CheckValue(value, slot);
        if (value is null || type.IsError)
        {
            return AgniType.Error;
        }

        string role = isOk ? "a success" : "a failure";
        if (!ExpectType(slot, type, value, $"In {expected}, {role} holds {WithArticle(slot)}"))
        {
            return AgniType.Error;
        }

        _symbols[call] = made;
        _symbols[callee] = made;
        return expected;
    }

    private AgniType CheckTry(SyntaxNode expression)
    {
        SyntaxNode? operand = TreeReader.FirstExpression(expression);
        SyntaxToken? mark = expression.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.Question);
        if (operand is null || mark is null || TreeReader.IsAlreadyReported(operand))
        {
            return AgniType.Error;
        }

        AgniType type = CheckValue(operand);
        if (type.IsError || _body is null)
        {
            return AgniType.Error;
        }

        if (!IsAbsentOrFailure(type))
        {
            Report(
                DiagnosticCodes.NothingToPassOn,
                mark.Span,
                $"'?' passes on an absent value or a failure, but this is {WithArticle(type)}, which is never absent and cannot fail. Remove the '?'.",
                fixes: [new SuggestedFix("Remove the '?'", [new TextEdit(Location(mark.Span), string.Empty)], isMachineSafe: true)]);
            return type;
        }

        AgniType target = _body.ReturnType;
        AgniType value = type.Element!;
        if (target.IsError)
        {
            return value;
        }

        bool absent = type.Kind == TypeKind.Option;
        if ((absent && target.Kind == TypeKind.Option) || (!absent && target.Kind == TypeKind.Result && target.Failure == type.Failure)
            || CheckFailureConversion(expression, mark, type, target))
        {
            return value;
        }

        if (InTransaction)
        {
            return PassOutOfTransaction(type, target, mark);
        }

        string passed = absent ? $"an absent value ({ShownType(type)})" : $"a failure ({ShownType(type.Failure!)})";
        string owner = _body.IsTest ? "A test" : $"'{_body.Name}'";
        string message = target.Kind switch
        {
            TypeKind.Nothing => $"'?' would pass on {passed} to the caller, but {owner} gives nothing back, so there is nowhere to pass it.",
            TypeKind.Option => $"'?' would pass on a failure ({ShownType(type.Failure!)}), but {owner} gives back {ShownType(target)}, which can be absent but cannot carry a failure.",
            TypeKind.Result when absent => $"'?' would pass on an absent value ({ShownType(type)}), but {owner} gives back {ShownType(target)}, which carries failures, not absent values.{ConversionHelp(type, target)}",
            TypeKind.Result => $"'?' would pass on a failure of type {ShownType(type.Failure!)}, but {owner} fails with {ShownType(target.Failure!)}.{ConversionHelp(type, target)}",
            _ => $"'?' would pass on {passed} to the caller, but {owner} gives back {ShownType(target)}, which can be neither absent nor a failure.",
        };
        string handle = absent
            ? " Handle it here with 'match' (Some(x) => ..., None => ...), or take the value with '.unwrap()', which stops the program if it is absent."
            : " Handle it here with 'match' (Ok(x) => ..., Err(e) => ...).";
        Report(DiagnosticCodes.NowhereToPassOn, mark.Span, message + handle);
        return value;
    }

    private AgniType CheckUnwrap(SyntaxNode call, SyntaxNode callee, SyntaxNode receiver, SyntaxToken nameToken, SyntaxNode[] arguments, AgniType type)
    {
        if (type.IsError)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (type.Kind != TypeKind.Option && type.Kind != TypeKind.Result)
        {
            if (type.Kind == TypeKind.Record && type.Data?.FindMember("unwrap") is not null)
            {
                return CheckMemberCall(call, nameToken, arguments, type);
            }

            Report(
                DiagnosticCodes.TypeMismatch,
                nameToken.Span,
                $"'.unwrap()' takes the value out of a value that may be absent (T?). This is {WithArticle(type)}, which is never absent, so there is nothing to unwrap.",
                fixes: [new SuggestedFix("Remove '.unwrap()'", [new TextEdit(Location(TextSpan.FromBounds(receiver.Span.End, call.Span.End)), string.Empty)], isMachineSafe: arguments.Length == 0)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (ReportSecretInUnwrap(nameToken, type))
        {
            CheckArgumentsQuietly(arguments);
            return type.Element ?? AgniType.Error;
        }

        _symbols[callee] = BuiltIns.Unwrap;
        _symbols[call] = BuiltIns.Unwrap;
        if (arguments.Length != 0)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'.unwrap()' takes no arguments, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
        }
        else if (type.Failure is { } failure)
        {
            if (CannotShowUnwrapError(failure))
            {
                Report(DiagnosticCodes.TypeMismatch, nameToken.Span,
                    $"'.unwrap()' must be able to show the error when it stops, but '{failure}' has no text form. Use 'match' to handle the error instead.");
            }
            else
            {
                RecordGenericRule(call, failure, GenericTypeRule.ShowUnwrapError);
            }
        }

        return type.Element!;
    }

    private static bool CannotShowUnwrapError(AgniType type) =>
        CollectionTypes.Find(type, static part =>
            part.Kind is TypeKind.ForeignObject or TypeKind.Function or TypeKind.Seq || part.Data is { IsKeeper: true },
            new HashSet<AgniType>(ReferenceEqualityComparer.Instance)) is not null;

    private bool IsBuiltInConstruction(SyntaxNode value)
    {
        SyntaxNode inner = TreeReader.Unwrap(value);
        return _symbols.TryGetValue(inner, out Symbol? symbol) && symbol is CaseSymbol { Owner.IsBuiltIn: true };
    }

    private bool ReportUnhandledValue(AgniType expected, AgniType actual, SyntaxNode value, string context)
    {
        if (!IsAbsentOrFailure(actual) || actual.Element != expected || IsBuiltInConstruction(value))
        {
            return false;
        }

        ReportUnhandled(value, actual, $"{context}, but this {(actual.Kind == TypeKind.Option ? "may be absent" : "may be a failure")} ({actual}).");
        return true;
    }

    private bool ReportUnhandledOperand(SyntaxNode operand, AgniType type, string use)
    {
        if (!IsAbsentOrFailure(type))
        {
            return false;
        }

        ReportUnhandled(operand, type, $"{use} needs a plain value, but this {(type.Kind == TypeKind.Option ? "may be absent" : "may be a failure")} ({type}).");
        return true;
    }

    private void ReportUnhandled(SyntaxNode value, AgniType type, string message)
    {
        bool absent = type.Kind == TypeKind.Option;
        bool canPassOn = CanPassFromHere(type);
        var fixes = new List<SuggestedFix>();
        if (canPassOn)
        {
            fixes.Add(new SuggestedFix(
                absent ? "Pass the absent case on to the caller with '?'" : "Pass the failure on to the caller with '?'",
                Appended(value, "?"),
                isMachineSafe: false));
        }

        if (absent)
        {
            fixes.Add(new SuggestedFix("Take the value with '.unwrap()', which stops the program if it is absent", Appended(value, ".unwrap()"), isMachineSafe: false));
        }

        string handle = absent
            ? $" Handle the absent case first: use 'match' (Some(x) => ..., None => ...){(canPassOn ? ", pass it on with '?'" : string.Empty)}, or take the value with '.unwrap()', which stops the program if it is absent."
            : $" Handle the failure first: use 'match' (Ok(x) => ..., Err(e) => ...){(canPassOn ? ", or pass it on with '?'" : string.Empty)}.";
        Report(absent ? DiagnosticCodes.AbsentValueNotHandled : DiagnosticCodes.FailureNotHandled, value.Span, message + handle, fixes: fixes);
    }

    private TextEdit[] Appended(SyntaxNode value, string text) =>
        TreeReader.IsSimpleOperand(value)
            ? [new TextEdit(Location(new TextSpan(value.Span.End, 0)), text)]
            : [new TextEdit(Location(new TextSpan(value.Span.Start, 0)), "("), new TextEdit(Location(new TextSpan(value.Span.End, 0)), ")" + text)];

    private void ReportIgnoredResult(SyntaxNode statement, SyntaxNode expression, AgniType type)
    {
        SyntaxNode inner = TreeReader.Unwrap(expression);
        string what = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? called)
            ? $"'{called.Name}' can fail, and its result ({type}) is not used"
            : $"This can fail, and its result ({type}) is not used";
        bool canPassOn = CanPassFromHere(type) && type.Element!.Kind == TypeKind.Nothing;
        var fixes = new List<SuggestedFix>();
        if (canPassOn)
        {
            fixes.Add(new SuggestedFix("Pass the failure on to the caller with '?'", Appended(expression, "?"), isMachineSafe: false));
        }

        fixes.Add(new SuggestedFix(
            "Ignore the failure on purpose: write 'let _ = ' in front",
            [new TextEdit(Location(new TextSpan(statement.Span.Start, 0)), "let _ = ")],
            isMachineSafe: false));
        Report(
            DiagnosticCodes.ResultIgnored,
            expression.Span,
            $"{what}, so a failure would go unnoticed. Handle it with 'match' (Ok(x) => ..., Err(e) => ...){(canPassOn ? ", pass it on with '?'" : string.Empty)}, or write 'let _ = ' in front to ignore it on purpose.",
            fixes: fixes);
    }

    private AgniType? HintFor(SyntaxNode place) =>
        place.Kind == SyntaxKind.NameExpression && place.ChildTokens().FirstOrDefault() is { IsMissing: false, Kind: TokenKind.Name } token
            && _scope.Lookup(TextOf(token)) is { } symbol and not FunctionSymbol
            ? symbol.Type
            : null;

    private (string Message, SuggestedFix? Fix)? BuiltInPatternCount(CaseSymbol made, SyntaxNode? list, int given, SyntaxToken nameToken)
    {
        if (BuiltInTypes.IsOkWithoutValue(made))
        {
            return list is null
                ? ($"A success of {made.Owner.Name} gives nothing back; its pattern is written Ok().",
                    new SuggestedFix("Write 'Ok()'", [new TextEdit(Location(new TextSpan(nameToken.Span.End, 0)), "()")], isMachineSafe: true))
                : ($"A success of {made.Owner.Name} gives nothing back, so there is nothing inside its pattern: Ok().",
                    new SuggestedFix("Write 'Ok()'", [new TextEdit(Location(list.Span), "()")], isMachineSafe: false));
        }

        if (made.Fields.Count == 0)
        {
            return list is null
                ? null
                : ("'None' holds no value, so its pattern is written without brackets: None.",
                    new SuggestedFix("Remove the brackets", [new TextEdit(Location(list.Span), string.Empty)], isMachineSafe: given == 0));
        }

        if (list is null)
        {
            return ($"'{made.Name}' holds a value, so its pattern is written {made.Name}(x), or {made.Name}(_) when the value is not needed.",
                new SuggestedFix($"Write {made.Name}(_)", [new TextEdit(Location(new TextSpan(nameToken.Span.End, 0)), "(_)")], isMachineSafe: true));
        }

        return ($"'{made.Name}' holds exactly one value, so its pattern has one pattern inside, as in {made.Name}(x); this one has {given}.", null);
    }
}
