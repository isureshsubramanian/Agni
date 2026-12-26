using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private AgniType CheckValue(SyntaxNode expression) => RequireValue(expression, CheckValueOrNothing(expression));

    private AgniType CheckValueOrNothing(SyntaxNode expression) =>
        expression.Kind == SyntaxKind.IfExpression ? Record(expression, CheckIfValue(expression, TakeExpected())) : CheckExpression(expression);

    private AgniType RequireValue(SyntaxNode expression, AgniType type)
    {
        if (type.Kind != TypeKind.Nothing)
        {
            return type;
        }

        SyntaxNode inner = WithoutAwait(TreeReader.Unwrap(expression));
        if (IsLemmaCall(inner))
        {
            return AgniType.Error;
        }

        string message = inner.Kind == SyntaxKind.CallExpression && _symbols.TryGetValue(inner, out Symbol? called)
            ? $"'{called.Name}' gives nothing back, so there is no result to use here. Call it on a line of its own."
            : inner.Kind == SyntaxKind.IfExpression
                ? "This 'if' gives no value, because its blocks do not end with a value. Use it as a statement, or end every block with a value."
                : "This gives no value (Nothing), so there is nothing to use here.";
        Report(DiagnosticCodes.NoValueToUse, inner.Span, message);
        return AgniType.Error;
    }

    private static string WithArticle(AgniType type)
    {
        string name = type.ToString();
        return (name.Length > 0 && "AEIOUaeiou".Contains(name[0], StringComparison.Ordinal) ? "an " : "a ") + name;
    }

    private static string Capitalised(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private AgniType Record(SyntaxNode expression, AgniType type)
    {
        _types[expression] = type;
        return type;
    }

    private AgniType CheckExpression(SyntaxNode expression)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        AgniType? expected = TakeExpected();
        return Record(expression, IsBroken(expression) ? AgniType.Error : Compute(expression, expected));
    }

    private bool IsBroken(SyntaxNode expression) =>
        expression.Kind is not (SyntaxKind.IfExpression or SyntaxKind.MatchExpression) && _broken.Contains(expression);

    private AgniType Compute(SyntaxNode expression, AgniType? expected)
    {
        NoteWantedSettings(expression, expected);
        NoteWantedCall(expression, expected);
        NoteWantedRead(expression, expected);
        if (WebAddressReader.IsWebAddress(expression))
        {
            return CheckWebAddress(expression);
        }

        switch (expression.Kind)
        {
            case SyntaxKind.LiteralExpression:
                return LiteralType(expression);
            case SyntaxKind.TextExpression:
                CheckTextHoles(expression);
                return AgniType.Text;
            case SyntaxKind.SqlExpression:
                return ReportCommandOutsideCall(expression);
            case SyntaxKind.NameExpression:
                return CheckName(expression, expected);
            case SyntaxKind.ParenthesizedExpression:
                return TreeReader.FirstExpression(expression) is { } inner ? CheckValueOrNothing(inner, expected) : AgniType.Error;
            case SyntaxKind.BinaryExpression:
                return CheckBinary(expression);
            case SyntaxKind.UnaryExpression:
                NoteWantedRows(expression, expected);
                return CheckUnary(expression, expected);
            case SyntaxKind.CallExpression:
                return CheckedInTransaction(expression, CheckCall(expression, expected));
            case SyntaxKind.IfExpression:
                return CheckIfValue(expression, expected);
            case SyntaxKind.ListExpression:
                return CheckListLiteral(expression, expected);
            case SyntaxKind.MapExpression:
                return CheckMapLiteral(expression, expected);
            case SyntaxKind.FieldAccessExpression:
                return CheckFieldRead(expression);
            case SyntaxKind.MatchExpression:
                return CheckMatchValue(expression, expected);
            case SyntaxKind.IndexExpression:
                return CheckIndex(expression);
            case SyntaxKind.TryExpression:
                ReportTryInsideTask(expression);
                NoteWantedRows(expression, expected);
                return CheckTryInPromise(expression) ?? CheckTry(expression);
            case SyntaxKind.OldExpression:
                return CheckOld(expression, expected);
            case SyntaxKind.FunctionExpression:
                return CheckFunctionExpression(expression);
            case SyntaxKind.QuantifierExpression:
                return CheckQuantifier(expression);
            case SyntaxKind.ParallelExpression:
                return CheckParallel(expression);
            case SyntaxKind.ParallelForExpression:
                return CheckParallelFor(expression);
            case SyntaxKind.WithExpression:
                return CheckWithValue(expression, expected);
            case SyntaxKind.TransactionExpression:
                return CheckTransaction(expression);
            case SyntaxKind.LinkExpression:
                return CheckLink(expression);
            default:
                return AgniType.Error;
        }
    }

    private static AgniType LiteralType(SyntaxNode literal) => literal.ChildTokens().FirstOrDefault()?.Kind switch
    {
        TokenKind.IntegerLiteral => AgniType.IntType,
        TokenKind.FloatLiteral => AgniType.FloatType,
        TokenKind.TextLiteral => AgniType.Text,
        TokenKind.TrueKeyword or TokenKind.FalseKeyword => AgniType.Bool,
        _ => AgniType.Error,
    };

    private void CheckTextHoles(SyntaxNode text)
    {
        foreach (SyntaxNode hole in text.ChildNodes().Where(n => n.Kind == SyntaxKind.TextHole))
        {
            if (TreeReader.FirstExpression(hole) is not { } inserted)
            {
                continue;
            }

            AgniType type = CheckValue(inserted);
            if (ReportSecretShown(inserted, type, "inserted into a text") || ReportDatabasePrinting(inserted, type) || ReportForeignObjectPrinting(inserted, type) || ReportSequencePrinting(inserted, type) || ReportKeeperPrinted(inserted, type))
            {
                continue;
            }

            RecordPrintRules(inserted, type);
            if (!type.IsError && CollectionTypes.CannotPrint(type))
            {
                ReportNotYetSupported(inserted.Span, $"Inserting {WithArticle(type)} into a text ({CollectionTypes.UndecidedPart(type, printing: true)}) is");
            }
            else if (!type.IsError && !type.CanBeInsertedInText)
            {
                Report(
                    DiagnosticCodes.TypeMismatch,
                    inserted.Span,
                    $"{Capitalised(WithArticle(type))} cannot be inserted into a text; only Int, Float, Bool, Text and Byte values can.");
            }
        }
    }

    private AgniType CheckName(SyntaxNode expression, AgniType? expected)
    {
        SyntaxToken? token = expression.ChildTokens().FirstOrDefault();
        if (token is null || token.IsMissing)
        {
            return AgniType.Error;
        }

        string name = TextOf(token);
        switch (token.Kind)
        {
            case TokenKind.ResultKeyword:
                return CheckResultName(token);
            case TokenKind.ValueKeyword when CheckRuleValue(expression) is { } checkedValue:
                return checkedValue;
            case TokenKind.ValueKeyword:
                ReportNotYetSupported(token.Span, $"'{name}', which belongs in promises and type rules, is");
                return AgniType.Error;
            case TokenKind.TypeName when _scope.Lookup(name) is null && BuiltInTypes.IsCaseName(name):
                return CheckBareBuiltInCase(expression, token, expected);
            case TokenKind.TypeName when _scope.Lookup(name) is null && CheckBareCase(expression, token, expected) is { } made:
                return made;
            case TokenKind.TypeName when _scope.Lookup(name) is null && _brokenData.Count > 0:
                return AgniType.Error;
            case TokenKind.TypeName when _scope.Lookup(name) is null:
                ReportUnknownCapitalName(token, call: false);
                return AgniType.Error;
            default:
                break;
        }

        Symbol? symbol = _scope.Lookup(name);
        if (symbol is null)
        {
            ReportUnknownName(token, wantFunction: false);
            return AgniType.Error;
        }

        _symbols[expression] = symbol;
        if (symbol is FunctionSymbol function)
        {
            _functionValueUses.Add((expression, function));
            return CheckFunctionAsValue(expression, token, function, expected);
        }

        NoteNameUse(expression, symbol);
        ReportKeeperFieldInPromise(expression, symbol);
        return symbol.Type;
    }

    private void ReportUnknownName(SyntaxToken token, bool wantFunction)
    {
        if (!wantFunction && (_body is { HeaderBroken: true } || _scope.LostNameVisible()))
        {
            return;
        }

        string name = TextOf(token);
        if (_lostDeclarationNames.Contains(name))
        {
            return;
        }

        IEnumerable<Symbol> visible = _scope.VisibleSymbols().Where(s => (s is FunctionSymbol) == wantFunction);
        IReadOnlyList<string> closest = NameDistance.Closest(name, visible.Select(s => s.Name));
        if (wantFunction && closest.Any(c => _scope.Lookup(c) is FunctionSymbol f && _brokenBindings.Contains(f)))
        {
            return;
        }

        if (wantFunction && closest.Count == 0 && _hasStrayLines)
        {
            return;
        }

        string message = wantFunction ? $"There is no function named '{name}'." : $"The name '{name}' is not known here.";
        SuggestedFix? fix = null;
        if (closest.Count == 1)
        {
            message += $" Did you mean '{closest[0]}'?";
            fix = new SuggestedFix(
                $"Use '{closest[0]}'",
                [new TextEdit(Location(token.Span), closest[0])],
                isMachineSafe: NameDistance.Between(name, closest[0]) <= 1);
        }
        else if (closest.Count > 1)
        {
            message += $" Close names: {string.Join(", ", closest.Select(c => $"'{c}'"))}.";
        }

        Report(DiagnosticCodes.UnknownName, token.Span, message, fixes: fix is null ? null : [fix]);
        NoteUnknownName(name, wantFunction, fix is not null);
        if (!wantFunction && _body is { } body)
        {
            _unknownValues.Add(new UnknownValue(body.Declaration, name, _diagnostics[^1]));
            Symbol[] candidates = [.. visible.Where(s => s.Kind is SymbolKind.Field or SymbolKind.Parameter
                && NameDistance.Between(name, s.Name) == 1)];
            if (candidates.Length == 1)
            {
                _unknownLabelCandidates.Add(new UnknownUse(_diagnostics.Count - 1, name, candidates[0]));
            }
        }

        if (closest.Count == 1 && _scope.Lookup(closest[0]) is { } meant)
        {
            _unknownUses.Add(new UnknownUse(_diagnostics.Count - 1, name, meant));
        }
    }

    private void ReportUnknownCapitalName(SyntaxToken token, bool call)
    {
        if (_body is { HeaderBroken: true } || _scope.LostNameVisible() || _brokenData.Count > 0)
        {
            return;
        }

        string name = TextOf(token);
        if (_lostDeclarationNames.Contains(name))
        {
            return;
        }

        IEnumerable<string> values = _scope.VisibleSymbols()
            .Where(s => !s.Type.IsError && (call ? s is FunctionSymbol || s.Type.Kind == TypeKind.Function : s is not FunctionSymbol))
            .Where(s => s is not FunctionSymbol { IsBuiltIn: true } || string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(s => s.Name);
        IEnumerable<string> makers = _cases.Keys.Concat(BuiltInCaseNames).Where(c => !_clashedTypeNames.Contains(c));
        IReadOnlyList<string> closest = NameDistance.Closest(name, values.Concat(makers));
        if (call && closest.Count == 0 && _hasStrayLines)
        {
            return;
        }

        string message = call
            ? $"There is no function, record or case named '{name}'."
            : $"The name '{name}' is not known here.";
        SuggestedFix? fix = null;
        if (closest.Count == 1)
        {
            message += $" Did you mean '{closest[0]}'?";
            bool safe = NameDistance.Between(name, closest[0]) <= 1
                && (call ? _scope.Lookup(closest[0]) is FunctionSymbol : _scope.Lookup(closest[0]) is { } value && value is not FunctionSymbol);
            fix = new SuggestedFix($"Use '{closest[0]}'", [new TextEdit(Location(token.Span), closest[0])], isMachineSafe: safe);
        }
        else if (closest.Count > 1)
        {
            message += $" Close names: {string.Join(", ", closest.Select(c => $"'{c}'"))}.";
        }

        Report(DiagnosticCodes.UnknownName, token.Span, message, fixes: fix is null ? null : [fix]);
        NoteUnknownName(name, call, fix is not null);
    }

    private AgniType CheckUnary(SyntaxNode expression, AgniType? expected)
    {
        SyntaxToken? op = expression.ChildTokens().FirstOrDefault();
        SyntaxNode? operand = TreeReader.FirstExpression(expression);
        if (op is null || operand is null)
        {
            return AgniType.Error;
        }

        if (op.Kind == TokenKind.FrozenKeyword)
        {
            AgniType frozen = CheckValue(operand, expected);
            ReportFrozenWithoutEffect(op, operand, frozen);
            return frozen;
        }

        if (op.Kind == TokenKind.AwaitKeyword)
        {
            return CheckAwaitOrTransaction(expression, op, operand);
        }

        AgniType type = CheckValue(operand).Plain;
        if (type.IsError || ReportUnhandledOperand(operand, type, $"'{TextOf(op)}'"))
        {
            return op.Kind == TokenKind.NotKeyword ? AgniType.Bool : AgniType.Error;
        }

        switch (op.Kind)
        {
            case TokenKind.NotKeyword when type == AgniType.Bool:
            case TokenKind.Minus when type.IsNumber:
            case TokenKind.Tilde when type == AgniType.IntType:
                return type;
            case TokenKind.Minus or TokenKind.Tilde when type == AgniType.Byte:
                ReportByteArithmetic(op);
                return AgniType.Error;
            default:
                string needs = op.Kind switch
                {
                    TokenKind.NotKeyword => "a Bool",
                    TokenKind.Minus => "an Int or a Float",
                    _ => "an Int",
                };
                Report(
                    DiagnosticCodes.OperatorNotForType,
                    op.Span,
                    $"'{TextOf(op)}' works on {needs}; this is {type}.");
                return op.Kind == TokenKind.NotKeyword ? AgniType.Bool : AgniType.Error;
        }
    }

    private AgniType CheckBinary(SyntaxNode expression)
    {
        SyntaxToken? op = TreeReader.OperatorToken(expression);
        SyntaxNode[] operands = [.. TreeReader.Expressions(expression)];
        if (op is null || operands.Length != 2 || expression.ChildNodes().Any(TreeReader.IsAlreadyReported))
        {
            foreach (SyntaxNode operand in operands)
            {
                CheckValue(operand);
            }

            return AgniType.Error;
        }

        SyntaxNode left = operands[0];
        SyntaxNode right = operands[1];
        if (op.Kind == TokenKind.DotDot)
        {
            ReportNotYetSupported(expression.Span, "A range 'a..b' anywhere but in 'for x in a..b' is");
            return AgniType.Error;
        }

        AgniType leftType = CheckValue(left).Plain;
        AgniType rightType = (op.Kind is TokenKind.EqualEqual or TokenKind.BangEqual ? CheckValue(right, leftType) : CheckValue(right)).Plain;
        if (ReportDatabaseComparison(op, leftType, rightType))
        {
            return AgniType.Error;
        }

        if (op.Kind is TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual
            && (CollectionTypes.ContainsForeignObject(leftType) || CollectionTypes.ContainsForeignObject(rightType)))
        {
            Report(DiagnosticCodes.ForeignObjectCompared, op.Span, "Opaque .NET objects cannot be compared.");
            return AgniType.Error;
        }

        if ((leftType.Kind == TypeKind.TypeParameter || rightType.Kind == TypeKind.TypeParameter)
            && op.Kind is TokenKind.EqualEqual or TokenKind.BangEqual or TokenKind.Less or TokenKind.LessEqual or TokenKind.Greater or TokenKind.GreaterEqual)
        {
            return CheckLimitedComparison(expression, op, leftType, rightType);
        }

        if (op.Kind is not (TokenKind.EqualEqual or TokenKind.BangEqual)
            && (ReportUnhandledOperand(left, leftType, $"'{TextOf(op)}'") || ReportUnhandledOperand(right, rightType, $"'{TextOf(op)}'")))
        {
            return op.Kind is TokenKind.AndKeyword or TokenKind.OrKeyword or TokenKind.Less or TokenKind.LessEqual
                or TokenKind.Greater or TokenKind.GreaterEqual ? AgniType.Bool : AgniType.Error;
        }

        switch (op.Kind)
        {
            case TokenKind.AndKeyword:
            case TokenKind.OrKeyword:
                RequireBool(op, left, leftType);
                RequireBool(op, right, rightType);
                return AgniType.Bool;
            case TokenKind.EqualEqual:
            case TokenKind.BangEqual:
                TakeByteLiteralInComparison(left, ref leftType, right, ref rightType);
                if (ReportSecretCompared(op, leftType, rightType) || ReportInterfaceComparison(op, leftType, rightType) || ReportSequenceComparison(op, left, leftType, right, rightType)
                    || ReportKeeperCompared(op, leftType, rightType))
                {
                    return AgniType.Error;
                }

                CheckEquality(op, left, leftType, right, rightType);
                return AgniType.Bool;
            case TokenKind.Less:
            case TokenKind.LessEqual:
            case TokenKind.Greater:
            case TokenKind.GreaterEqual:
                TakeByteLiteralInComparison(left, ref leftType, right, ref rightType);
                CheckOrdering(op, left, leftType, right, rightType);
                return AgniType.Bool;
            case TokenKind.Ampersand:
            case TokenKind.Bar:
            case TokenKind.Caret:
            case TokenKind.LessLess:
            case TokenKind.GreaterGreater:
                return CheckBits(op, leftType, rightType);
            default:
                return CheckArithmetic(op, left, leftType, right, rightType);
        }
    }

    private void RequireBool(SyntaxToken op, SyntaxNode operand, AgniType type)
    {
        if (!type.IsError && type != AgniType.Bool && !ReportUnhandledOperand(operand, type, $"'{TextOf(op)}'"))
        {
            Report(
                DiagnosticCodes.OperatorNotForType,
                operand.Span,
                $"'{TextOf(op)}' joins two Bool values (true or false); this is {type}.");
        }
    }

    private void CheckEquality(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right, AgniType rightType)
    {
        if (leftType.IsError || rightType.IsError)
        {
            return;
        }

        if (IsIntFloatPair(leftType, rightType))
        {
            ReportMixedOperands(op, left, leftType, right);
            return;
        }

        if (leftType != rightType && CompareWebValueWithText(op, left, leftType, right, rightType))
        {
            return;
        }

        if (leftType != rightType)
        {
            Report(
                DiagnosticCodes.TypeMismatch,
                op.Span,
                $"'{TextOf(op)}' compares two values of the same type; here the left is {ShownType(leftType)} and the right is {ShownType(rightType)}.");
            return;
        }

        if (leftType == AgniType.Nothing)
        {
            Report(DiagnosticCodes.OperatorNotForType, op.Span, $"'{TextOf(op)}' cannot compare Nothing values.");
            return;
        }

        if (CollectionTypes.CannotCompare(leftType))
        {
            if (!CollectionTypes.CannotPrint(leftType) && CollectionTypes.ContainsTypeParameter(leftType))
            {
                Report(
                    DiagnosticCodes.NotYetSupported,
                    op.Span,
                    $"Comparing two values of type {leftType} with '{TextOf(op)}' is not supported for a value that contains a type parameter in this version of the compiler; this part was not checked.");
                return;
            }

            ReportNotYetSupported(op.Span, $"Comparing two values of type {leftType} with '{TextOf(op)}' ({CollectionTypes.UndecidedPart(leftType, printing: false)}) is");
        }
    }

    private void CheckOrdering(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right, AgniType rightType)
    {
        if (leftType.IsError || rightType.IsError)
        {
            return;
        }

        if (IsIntFloatPair(leftType, rightType))
        {
            ReportMixedOperands(op, left, leftType, right);
            return;
        }

        if (leftType == rightType && (leftType.Kind is TypeKind.IntType or TypeKind.FloatType or TypeKind.Byte || WebValueTypes.IsOrdered(leftType)))
        {
            return;
        }

        if ((WebValueTypes.IsOrdered(leftType) || WebValueTypes.IsOrdered(rightType)) && CompareWebValueWithText(op, left, leftType, right, rightType))
        {
            return;
        }

        if (leftType == rightType && leftType == AgniType.Text)
        {
            Report(
                DiagnosticCodes.OperatorNotForType,
                op.Span,
                $"'{TextOf(op)}' does not put texts in order, because the order of texts depends on language and country. Use the function 'compare_text(a, b)', which orders texts in one fixed way, by character code.");
            return;
        }

        Report(
            DiagnosticCodes.OperatorNotForType,
            op.Span,
            $"'{TextOf(op)}' compares two numbers of the same type; here the left is {ShownType(leftType)} and the right is {ShownType(rightType)}.");
    }

    private AgniType CheckBits(SyntaxToken op, AgniType leftType, AgniType rightType)
    {
        if (leftType.IsError || rightType.IsError)
        {
            return AgniType.Error;
        }

        if (leftType == AgniType.IntType && rightType == AgniType.IntType)
        {
            return AgniType.IntType;
        }

        if (leftType == AgniType.Byte || rightType == AgniType.Byte)
        {
            ReportByteArithmetic(op);
            return AgniType.Error;
        }

        string hint = leftType == AgniType.Bool && rightType == AgniType.Bool
            ? " For true and false, use 'and', 'or' and 'not'."
            : string.Empty;
        Report(
            DiagnosticCodes.OperatorNotForType,
            op.Span,
            $"'{TextOf(op)}' works on two Ints; here the left is {leftType} and the right is {rightType}.{hint}");
        return AgniType.Error;
    }

    private AgniType CheckArithmetic(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right, AgniType rightType)
    {
        leftType = leftType.Plain;
        rightType = rightType.Plain;
        if (leftType.IsError || rightType.IsError)
        {
            return AgniType.Error;
        }

        string symbol = ArithmeticSymbol(op.Kind);
        if (leftType == rightType && leftType.IsNumber)
        {
            return leftType;
        }

        if (IsIntFloatPair(leftType, rightType))
        {
            ReportMixedOperands(op, left, leftType, right);
            return AgniType.Error;
        }

        if (leftType == AgniType.Byte || rightType == AgniType.Byte)
        {
            ReportByteArithmetic(op);
            return AgniType.Error;
        }

        string hint = symbol == "+" && (leftType == AgniType.Text || rightType == AgniType.Text)
            ? " Text is not joined with '+'; insert the values into one text instead, as in \"{first}{second}\"."
            : string.Empty;
        Report(
            DiagnosticCodes.OperatorNotForType,
            op.Span,
            $"'{symbol}' works on two Ints or two Floats; here the left is {leftType} and the right is {rightType}.{hint}");
        return AgniType.Error;
    }

    private void ReportByteArithmetic(SyntaxToken op) =>
        Report(
            DiagnosticCodes.OperatorNotForType,
            op.Span,
            $"'{TextOf(op)}' does not work on Byte values; there is no arithmetic on bytes. Turn a Byte into an Int with '.to_int()' first.");

    private static string ArithmeticSymbol(TokenKind kind) => kind switch
    {
        TokenKind.Plus or TokenKind.PlusEqual => "+",
        TokenKind.Minus or TokenKind.MinusEqual => "-",
        TokenKind.Star or TokenKind.StarEqual => "*",
        TokenKind.Slash or TokenKind.SlashEqual => "/",
        _ => "%",
    };

    private static bool IsIntFloatPair(AgniType a, AgniType b) =>
        (a == AgniType.IntType && b == AgniType.FloatType) || (a == AgniType.FloatType && b == AgniType.IntType);

    private void ReportMixedOperands(SyntaxToken op, SyntaxNode left, AgniType leftType, SyntaxNode right)
    {
        SyntaxNode intSide = leftType == AgniType.IntType ? left : right;
        SyntaxNode floatSide = leftType == AgniType.IntType ? right : left;
        Report(
            DiagnosticCodes.IntAndFloatMixed,
            op.Span,
            $"'{TextOf(op)}' has an Int on one side and a Float on the other. Agni never converts between them by itself; write the conversion out.",
            [Related(intSide.Span, "this is the Int"), Related(floatSide.Span, "this is the Float")],
            [ConversionFix(intSide, "to_float"), ConversionFix(floatSide, "round")]);
    }

    private SuggestedFix ConversionFix(SyntaxNode value, string method)
    {
        string text = TextOf(value);
        string title = method == "to_float"
            ? $"Turn the Int into a Float: {Converted(value, text, method)}"
            : $"Round the Float to the nearest Int: {Converted(value, text, method)}";
        TextEdit[] edits = TreeReader.IsSimpleOperand(value)
            ? [new TextEdit(Location(new TextSpan(value.Span.End, 0)), $".{method}()")]
            : [new TextEdit(Location(new TextSpan(value.Span.Start, 0)), "("), new TextEdit(Location(new TextSpan(value.Span.End, 0)), $").{method}()")];
        return new SuggestedFix(title, edits, isMachineSafe: false);
    }

    private static string Converted(SyntaxNode value, string text, string method) =>
        TreeReader.IsSimpleOperand(value) ? $"{text}.{method}()" : $"({text}).{method}()";

    private bool ExpectType(AgniType expected, AgniType actual, SyntaxNode value, string context)
    {
        if (expected.IsError || actual.IsError || expected == actual)
        {
            return true;
        }

        if (ExpectWebValue(expected, actual, value, context) is { } webValue)
        {
            return webValue;
        }

        if (InterfaceWidens(expected, actual))
        {
            if (ReportSecretBehindInterface(value, actual, expected))
            {
                return false;
            }

            RecordInterfaceConversion(value, actual, expected.Interface!);
            return true;
        }

        if (expected.Kind == TypeKind.Range || actual.Kind == TypeKind.Range)
        {
            return ExpectRange(expected, actual, value, context);
        }

        if (expected == AgniType.Byte && actual == AgniType.IntType && TryTakeByteLiteral(value))
        {
            return true;
        }

        if (IsIntFloatPair(expected, actual))
        {
            Report(
                DiagnosticCodes.IntAndFloatMixed,
                value.Span,
                $"{context}, but this is {ShownType(actual)}. Agni never converts between Int and Float by itself; write the conversion out.",
                fixes: [ConversionFix(value, actual == AgniType.IntType ? "to_float" : "round")]);
            return false;
        }

        if (ReportUnhandledValue(expected, actual, value, context))
        {
            return false;
        }

        Report(DiagnosticCodes.TypeMismatch, value.Span, $"{context}, but this is {ShownType(actual)}.", fixes: WrapFix(expected, actual, value));
        return false;
    }

    private SuggestedFix[]? WrapFix(AgniType expected, AgniType actual, SyntaxNode value)
    {
        string? maker = expected.Kind == TypeKind.Option && expected.Element == actual ? BuiltInTypes.Some
            : expected.Kind == TypeKind.Result && expected.Element == actual ? BuiltInTypes.Ok
            : expected.Kind == TypeKind.Result && expected.Failure == actual ? BuiltInTypes.Err
            : null;
        if (maker is null)
        {
            return null;
        }

        return
        [
            new SuggestedFix(
                $"Write {maker}({TextOf(value)})",
                [new TextEdit(Location(new TextSpan(value.Span.Start, 0)), maker + "("), new TextEdit(Location(new TextSpan(value.Span.End, 0)), ")")],
                isMachineSafe: maker != BuiltInTypes.Err),
        ];
    }

    private AgniType CheckCall(SyntaxNode call, AgniType? expected)
    {
        SyntaxNode? callee = call.ChildNodes().FirstOrDefault();
        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        SyntaxNode[] arguments = argumentList is null ? [] : [.. argumentList.ChildNodes().Where(n => n.Kind == SyntaxKind.Argument)];
        if (callee is null || TreeReader.IsAlreadyReported(callee))
        {
            return AgniType.Error;
        }

        if (callee.Kind == SyntaxKind.FieldAccessExpression)
        {
            return CheckMethodCall(call, callee, arguments, expected);
        }

        if (callee.Kind != SyntaxKind.NameExpression)
        {
            ReportNotYetSupported(callee.Span, "Calling something other than a named function is");
            return AgniType.Error;
        }

        SyntaxToken? token = callee.ChildTokens().FirstOrDefault();
        if (token is null || token.IsMissing)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (token.Kind == TokenKind.TypeName && _scope.Lookup(TextOf(token)) is null && string.Equals(TextOf(token), CollectionTypes.SetName, StringComparison.Ordinal))
        {
            return CheckSetMaking(call, callee, arguments, argumentList, expected);
        }

        if (token.Kind == TokenKind.TypeName && _scope.Lookup(TextOf(token)) is null && BuiltInTypes.IsCaseName(TextOf(token)))
        {
            return CheckBuiltInConstruction(call, callee, TextOf(token), arguments, argumentList, expected);
        }

        if (token.Kind == TokenKind.TypeName && _scope.Lookup(TextOf(token)) is null && FindMaker(TextOf(token)) is { } maker)
        {
            return CheckConstruction(call, callee, maker, arguments, argumentList, expected);
        }

        if (ReportDatabaseTypeMade(token, arguments) || ReportJsonTypeMade(token, arguments) || ReportSettingsErrorMade(token, arguments) || ReportFrameworkValueMade(token, arguments) || ReportWebTestValueMade(token, arguments))
        {
            return AgniType.Error;
        }

        if (token.Kind != TokenKind.Name && _scope.Lookup(TextOf(token)) is null && _clashedTypeNames.Contains(TextOf(token)))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (token.Kind != TokenKind.Name && _scope.Lookup(TextOf(token)) is null && ReportRangeTypeCalled(token, arguments))
        {
            return AgniType.Error;
        }

        if (token.Kind != TokenKind.Name && _scope.Lookup(TextOf(token)) is null)
        {
            int before = _diagnostics.Count;
            ReportUnknownCapitalName(token, call: true);
            AgniType[] given = [.. arguments.Select(a => TreeReader.FirstExpression(a) is { } value ? CheckValue(value) : AgniType.Error)];
            if (before < _diagnostics.Count)
            {
                KeepSuggestionSafeOnlyIfCallChecks(before, arguments, given);
            }

            return AgniType.Error;
        }

        string name = TextOf(token);
        Symbol? symbol = _scope.Lookup(name);
        if (symbol is null)
        {
            int reported = _diagnostics.Count;
            ReportUnknownName(token, wantFunction: true);
            AgniType[] types = [.. arguments.Select(a => TreeReader.FirstExpression(a) is { } value ? CheckValue(value, AgniType.Error) : AgniType.Error)];
            if (reported < _diagnostics.Count)
            {
                KeepSuggestionSafeOnlyIfCallChecks(reported, arguments, types);
            }

            return AgniType.Error;
        }

        _symbols[callee] = symbol;
        if (symbol is not FunctionSymbol && symbol.Type.Kind == TypeKind.Function)
        {
            NoteNameUse(callee, symbol);
            return CheckFunctionValueCall(call, symbol, arguments, argumentList);
        }

        if (symbol is not FunctionSymbol && symbol.Type.IsError)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (symbol is not FunctionSymbol function)
        {
            Report(
                DiagnosticCodes.NotAFunction,
                token.Span,
                $"'{name}' is a {Describe(symbol)} of type {symbol.Type}, not a function, so it cannot be called.",
                symbol.Declaration is null ? null : [Related(symbol.NameSpan, "declared here")]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        return CheckNamedCall(call, function, arguments, argumentList, token, expected);
    }

    private AgniType CheckNamedCall(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList, SyntaxToken token, AgniType? expected = null)
    {
        _symbols[call] = function;
        if (_brokenBindings.Contains(function))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (function.ChangesOwner)
        {
            CheckOwnMutCall(call, function);
        }

        ReportMemberCalledFromInline(call, function);
        CheckAwaitedCall(call, function);
        if (WebSiteNames.IsServe(function))
        {
            return CheckServeCall(call, arguments, token);
        }

        if (WebTestFunctions.IsServer(function))
        {
            return CheckTestServerCall(call, arguments, token);
        }

        if (WebLogNames.IsLog(function))
        {
            return CheckLogCall(arguments, token);
        }

        if (NamedProperties.IsProperty(function) || function == BuiltIns.Sort)
        {
            return CheckPropertyCall(call, function, arguments, argumentList, expected);
        }

        if (JsonFunctions.Contains(function))
        {
            return CheckJsonCall(call, function, arguments, token, _wantedJson.GetValueOrDefault(call) ?? expected);
        }

        if (SettingsFunctions.Contains(function))
        {
            return CheckSettingsCall(call, arguments, token, _wantedSettings.GetValueOrDefault(call) ?? expected);
        }

        if (WebCallFunctions.Contains(function))
        {
            return CheckWebCall(call, function, arguments, token, _wantedCalls.GetValueOrDefault(call) ?? expected);
        }

        if (function.IsGeneric)
        {
            return CheckGenericArguments(call, function, arguments, argumentList, token, expected);
        }

        CheckArguments(call, function, arguments, argumentList);
        NoteDatabaseOpened(call, function);
        if (_body?.Owner is { TypeParameters.Count: > 0 } owner && owner.Members.Any(member => member.Function == function))
        {
            RecordGenericUse(function, token.Span, owner.TypeParameters, owner.TypeParameters);
        }

        return function.ReturnType;
    }

    private void KeepSuggestionSafeOnlyIfCallChecks(int index, SyntaxNode[] arguments, AgniType[] types)
    {
        Diagnostic old = _diagnostics[index];
        if (old.Fixes.Count == 0 || !old.Fixes.Any(f => f.IsMachineSafe))
        {
            return;
        }

        string suggested = old.Fixes[0].Edits[0].Replacement;
        bool checks = _scope.Lookup(suggested) is FunctionSymbol function
            && !_brokenBindings.Contains(function)
            && function.Parameters.Count == arguments.Length
            && Enumerable.Range(0, arguments.Length).All(i => ArgumentFits(arguments[i], types[i], function.Parameters[i]));
        if (checks)
        {
            return;
        }

        _diagnostics[index] = new Diagnostic(
            old.Code,
            old.Severity,
            old.Message,
            old.Location,
            old.Related,
            [.. old.Fixes.Select(f => new SuggestedFix(f.Title, f.Edits, false))]);
    }

    private bool ArgumentFits(SyntaxNode argument, AgniType type, ParameterSymbol parameter)
    {
        if (type.IsError || parameter.Type.IsError || type != parameter.Type || PassingMode(new ArgumentSyntax(argument).Marker) != parameter.Marker)
        {
            return false;
        }

        return LabelFits(new ArgumentSyntax(argument).Label, parameter);
    }

    private bool LabelFits(SyntaxToken? label, ParameterSymbol parameter) =>
        label is null || label.IsMissing || string.Equals(TextOf(label), parameter.Name, StringComparison.Ordinal);

    private static string Describe(Symbol symbol) => symbol.Kind switch
    {
        SymbolKind.Parameter => "parameter",
        SymbolKind.VarVariable => "variable",
        SymbolKind.LoopValue => "loop value",
        _ => "value",
    };

    private void CheckArgumentsQuietly(IEnumerable<SyntaxNode> arguments)
    {
        foreach (SyntaxNode argument in arguments)
        {
            if (TreeReader.FirstExpression(argument) is { } value && TreeReader.Unwrap(value).Kind != SyntaxKind.SqlExpression)
            {
                CheckValue(value, AgniType.Error);
            }
        }
    }

    private void CheckArguments(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList)
    {
        if (arguments.Length != function.Parameters.Count)
        {
            int count = function.Parameters.Count;
            string wants = count switch
            {
                0 => "no arguments",
                1 => "1 argument",
                _ => $"{count} arguments",
            };
            Report(
                DiagnosticCodes.WrongArgumentCount,
                (argumentList ?? call).Span,
                $"'{function.Name}' takes {wants} ({string.Join(", ", function.Parameters.Select(p => $"{p.Name}: {p.Type}"))}), but this call gives {arguments.Length}.",
                function.IsBuiltIn ? null : [Related(function, "the function is declared here")]);
            NoteWrongArgumentCount(function, call, arguments.Length);
            CheckArgumentsQuietly(arguments);
            return;
        }

        if (LabelledOutOfOrder(function, arguments) is { } order)
        {
            ReportArgumentsOutOfOrder(function, arguments, order, argumentList ?? call);
            for (int i = 0; i < arguments.Length; i++)
            {
                SyntaxNode value = TreeReader.FirstExpression(arguments[i])!;
                ParameterSymbol parameter = function.Parameters[order[i]];
                CheckArgumentLabel(arguments[i], parameter, function);
                AgniType type = CheckValue(value, parameter.Type);
                if (!ReportMutInterfaceArgument(arguments[i], type, parameter, function, value)
                    && !ReportMutRangeArgument(arguments[i], type, parameter, function, value))
                {
                    ExpectType(parameter.Type, type, value, $"Parameter '{parameter.Name}' of '{function.Name}' is {ShownType(parameter.Type)}");
                    CheckArgumentMarker(arguments[i], value, type, parameter, function);
                }
            }

            return;
        }

        var types = new AgniType[arguments.Length];
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode? value = TreeReader.FirstExpression(arguments[i]);
            types[i] = value is null ? AgniType.Error : CheckValue(value, i < function.Parameters.Count ? function.Parameters[i].Type : null);
        }

        (int First, int Second)? swapped = SwappedArguments(function, arguments, types);
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode argument = arguments[i];
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            AgniType type = types[i];
            if (i >= function.Parameters.Count || value is null)
            {
                continue;
            }

            ParameterSymbol parameter = function.Parameters[i];
            if (swapped is { } pair && (pair.First == i || pair.Second == i))
            {
                continue;
            }

            CheckArgumentLabel(argument, parameter, function);

            if (ReportMutInterfaceArgument(argument, type, parameter, function, value)
                || ReportMutRangeArgument(argument, type, parameter, function, value))
            {
                continue;
            }

            if (function == BuiltIns.Print)
            {
                if (ReportForeignObjectPrinting(value, type) || ReportSequencePrinting(value, type))
                {
                    continue;
                }

                if (CollectionTypes.ContainsInterface(type))
                {
                    if (!ReportKeeperPrinted(value, type))
                    {
                        RecordPrintRules(value, type);
                        if (CollectionTypes.CannotPrint(type))
                        {
                            ReportNotYetSupported(value.Span, $"Printing {WithArticle(type)} ({CollectionTypes.UndecidedPart(type, printing: true)}) is");
                        }
                    }

                    continue;
                }
            }

            ExpectType(parameter.Type, type, value, $"Parameter '{parameter.Name}' of '{function.Name}' is {parameter.Type}");
            CheckArgumentMarker(argument, value, type, parameter, function);
        }
    }

    private int[]? LabelledOutOfOrder(FunctionSymbol function, SyntaxNode[] arguments)
    {
        if (arguments.Length != function.Parameters.Count || arguments.Length < 2)
        {
            return null;
        }

        var order = new int[arguments.Length];
        var used = new bool[arguments.Length];
        bool moved = false;
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxToken? label = arguments[i].ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);
            if (label is null || label.IsMissing || arguments[i].ChildToken(TokenKind.Colon) is null || TreeReader.FirstExpression(arguments[i]) is null)
            {
                return null;
            }

            string text = TextOf(label);
            int index = -1;
            for (int p = 0; p < function.Parameters.Count; p++)
            {
                if (string.Equals(function.Parameters[p].Name, text, StringComparison.Ordinal))
                {
                    index = p;
                }
            }

            if (index < 0 || used[index])
            {
                return null;
            }

            used[index] = true;
            order[i] = index;
            moved |= index != i;
        }

        return moved ? order : null;
    }

    private void ReportArgumentsOutOfOrder(FunctionSymbol function, SyntaxNode[] arguments, int[] order, SyntaxNode at)
    {
        var edits = new List<TextEdit>();
        for (int i = 0; i < arguments.Length; i++)
        {
            int from = Array.IndexOf(order, i);
            edits.Add(new TextEdit(Location(arguments[i].Span), TextOf(arguments[from])));
        }

        bool plain = arguments.All(a => !a.DescendantNodesAndSelf().Any(n => n.Kind is SyntaxKind.CallExpression or SyntaxKind.FunctionExpression));
        Report(
            DiagnosticCodes.ArgumentNameMismatch,
            at.Span,
            $"The labels match the parameters of '{function.Name}', but in a different order; arguments are written in the order of the parameters ({string.Join(", ", function.Parameters.Select(p => p.Name))}).",
            function.IsBuiltIn ? null : [Related(function, "the function is declared here")],
            [new SuggestedFix("Put the arguments in the order of the parameters, each value with its label", edits, isMachineSafe: plain)]);
    }

    private void CheckArgumentLabel(SyntaxNode argument, ParameterSymbol parameter, FunctionSymbol function)
    {
        SyntaxToken? label = argument.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);
        if (label is null || label.IsMissing || argument.ChildToken(TokenKind.Colon) is null || parameter.Name.Length == 0)
        {
            return;
        }

        if (string.Equals(TextOf(label), parameter.Name, StringComparison.Ordinal))
        {
            NoteMatchingLabel(parameter, label);

            return;
        }

        Report(
            DiagnosticCodes.ArgumentNameMismatch,
            label.Span,
            $"This argument is labelled '{TextOf(label)}', but the parameter of '{function.Name}' in this position is '{parameter.Name}'.",
            fixes: [new SuggestedFix($"Use the label '{parameter.Name}'", [new TextEdit(Location(label.Span), parameter.Name)], isMachineSafe: true)]);
        NoteWrongLabel(parameter, label);
    }

    private AgniType CheckMethodCall(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, AgniType? expected = null)
    {
        SyntaxNode? receiver = TreeReader.FirstExpression(callee);
        SyntaxToken? nameToken = callee.ChildTokens().LastOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName);
        if (receiver is null || nameToken is null || nameToken.IsMissing)
        {
            return AgniType.Error;
        }

        if (TryGetModule(receiver, out string moduleName, out CheckedFile? module))
        {
            return CheckModuleCall(call, callee, arguments, nameToken, moduleName, module, expected);
        }

        if (CheckQualifiedRangeCall(call, receiver, arguments, nameToken) is { } qualifiedRange)
        {
            return qualifiedRange;
        }

        if (CheckRangeCall(call, callee, arguments, nameToken) is { } converted)
        {
            return converted;
        }

        if (CheckWebValueConversion(call, receiver, arguments, nameToken) is { } webValue)
        {
            return webValue;
        }

        string name = TextOf(nameToken);
        AgniType known = name == BuiltIns.OrErr.Name && expected is { Kind: TypeKind.Result, Element: { Kind: not TypeKind.Nothing } item }
            ? CheckValue(receiver, BuiltInTypes.OptionOf(item))
            : CheckValue(receiver);
        if (CheckKeeperCallOutsideWith(call, receiver, nameToken, arguments, known) is { } refused)
        {
            return refused;
        }

        if (BuiltInTypes.HasWebTestFunctions(known))
        {
            return CheckWebTestCall(call, receiver, nameToken, arguments, known, expected);
        }

        if (ReferenceEquals(known, BuiltInTypes.Files))
        {
            return CheckFileCall(call, nameToken, arguments);
        }

        if (known.Kind == TypeKind.Database)
        {
            return CheckDatabaseCall(call, callee, receiver, nameToken, arguments, expected);
        }

        if (PageNames.IsRequest(known))
        {
            return CheckPageCall(call, nameToken, arguments);
        }

        if (known.Kind == TypeKind.TypeParameter)
        {
            return CheckLimitedMemberCall(call, known, nameToken, arguments);
        }

        if (known.Interface is { } iface)
        {
            return CheckInterfaceCall(call, iface, nameToken, arguments);
        }

        if (AccountTypes.IsUser(known) && name == AccountTypes.HasName)
        {
            return CheckUserHas(call, callee, arguments);
        }

        if (known.Kind == TypeKind.Option && name == BuiltIns.OrErr.Name)
        {
            return CheckOrErr(call, callee, arguments, known, expected);
        }

        if (string.Equals(name, BuiltIns.Unwrap.Name, StringComparison.Ordinal))
        {
            return CheckUnwrap(call, callee, receiver, nameToken, arguments, known);
        }

        if (known.Kind == TypeKind.Seq)
        {
            return CheckSequenceMethod(call, callee, nameToken, arguments, known);
        }

        if (CollectionTypes.IsMethodName(name) || string.Equals(name, CollectionTypes.LengthName, StringComparison.Ordinal))
        {
            if (known.IsCollection || known.IsSet)
            {
                return CheckCollectionCall(call, receiver, nameToken, arguments, known);
            }
        }

        if (TextMethods.IsName(name))
        {
            if (TextMethods.IsText(known))
            {
                return CheckTextCall(call, callee, receiver, nameToken, arguments);
            }
        }

        if (!BuiltIns.IsMethodName(name) && IsMemberFunctionName(name))
        {
            return CheckMemberCall(call, nameToken, arguments, known);
        }

        if (!BuiltIns.IsMethodName(name))
        {
            if (known.IsCollection || known.IsSet)
            {
                return CheckCollectionCall(call, receiver, nameToken, arguments, known);
            }

            if (known.IsData)
            {
                return CheckMemberCall(call, nameToken, arguments, known);
            }

            if (known is { IsError: true })
            {
                CheckArgumentsQuietly(arguments);
                return AgniType.Error;
            }

            if ((known.Plain == AgniType.IntType && string.Equals(name, "to_byte", StringComparison.Ordinal))
                || (TextMethods.IsText(known) && name is "trim_start" or "trim_end"))
            {
                CheckArgumentsQuietly(arguments);
                ReportNotYetSupported(callee.Span, $"Calling '.{name}()' on a value is");
                return AgniType.Error;
            }

            CheckArgumentsQuietly(arguments);
            ReportUnknownNonDataMethod(receiver, nameToken, known, name);
            return AgniType.Error;
        }

        AgniType receiverType = known.Plain;
        if (receiverType.IsData)
        {
            return CheckMemberCall(call, nameToken, arguments, receiverType);
        }

        if (receiverType.IsError)
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        FunctionSymbol? method = BuiltIns.FindMethod(name, receiverType);
        if (method is null)
        {
            FunctionSymbol any = BuiltIns.Methods.First(m => string.Equals(m.Name, name, StringComparison.Ordinal));
            Report(
                DiagnosticCodes.TypeMismatch,
                nameToken.Span,
                $"'.{name}()' works on {any.Parameters[0].Type}; this value is {receiverType}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        _symbols[callee] = method;
        _symbols[call] = method;
        if (arguments.Length != 0)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'.{name}()' takes no arguments, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
        }

        return method.ReturnType;
    }

    private void ReportUnknownNonRecordField(SyntaxToken nameToken, AgniType targetType, string name)
    {
        AgniType plain = targetType.Plain;
        string message;
        if (BuiltIns.FindMethod(name, plain) is not null
            || targetType.Interface?.FindMember(name) is not null
            || (targetType.Kind == TypeKind.TypeParameter && targetType.Limit?.Interface?.FindMember(name) is not null))
        {
            message = $"'{name}' is a function of {WithArticle(targetType)}; call it with brackets: '.{name}()'.";
        }
        else if (plain == AgniType.IntType)
        {
            message = $"{Capitalised(WithArticle(targetType))} has no field named '{name}'. It has '.to_float()'.";
        }
        else if (plain == AgniType.FloatType)
        {
            message = $"{Capitalised(WithArticle(targetType))} has no field named '{name}'. It has '.round()', '.is_nan()' and '.is_finite()'.";
        }
        else if (plain == AgniType.Byte)
        {
            message = $"{Capitalised(WithArticle(targetType))} has no field named '{name}'. It has '.to_int()'.";
        }
        else if (plain == AgniType.Bool)
        {
            message = $"A Bool has no field named '{name}'.";
        }
        else if (targetType.Kind == TypeKind.Seq)
        {
            message = $"A {targetType} has no field named '{name}'. Loop over it with 'for', or call '.to_list()'.";
        }
        else if (targetType.Interface is { } iface)
        {
            message = $"The interface '{iface.Name}' has no field named '{name}'; an interface declares only functions.";
        }
        else
        {
            message = $"{Capitalised(WithArticle(targetType))} has no field named '{name}'.";
        }

        Report(DiagnosticCodes.UnknownField, nameToken.Span, message);
    }

    private void ReportUnknownNonDataMethod(SyntaxNode receiver, SyntaxToken nameToken, AgniType known, string name)
    {
        AgniType plain = known.Plain;
        string message;
        if (name is "toString" or "to_string" or "to_text" or "ToString")
        {
            string receiverText = TextOf(receiver);
            string hole = !receiverText.Contains('\n', StringComparison.Ordinal) && !receiverText.Contains('"', StringComparison.Ordinal)
                ? $"\"{{{receiverText}}}\""
                : "\"{x}\"";
            message = $"{Capitalised(WithArticle(known))} has no function '{name}'. Insert the value into a text instead, as in {hole}.";
        }
        else if (TextMethods.IsText(known))
        {
            if (name is "len" or "size" or "count")
            {
                message = $"A Text has no function '{name}'. Read the number of characters with '{TextOf(receiver)}.length'.";
            }
            else if (NameDistance.Closest(name, TextMethods.All.Select(m => m.Name)) is [string closeText])
            {
                message = $"A Text has no function '{name}'. Did you mean '.{closeText}(...)'?";
            }
            else
            {
                message = $"A Text has no function '{name}'. It has {TextMethods.List}.";
            }
        }
        else if (plain == AgniType.IntType)
        {
            message = NameDistance.Closest(name, [BuiltIns.ToFloat.Name]) is [string closeInt]
                ? $"{Capitalised(WithArticle(known))} has no function '{name}'. Did you mean '.{closeInt}()'?"
                : $"{Capitalised(WithArticle(known))} has no function '{name}'. It has '.to_float()'.";
        }
        else if (plain == AgniType.FloatType)
        {
            message = NameDistance.Closest(name, [BuiltIns.Round.Name, BuiltIns.IsNaN.Name, BuiltIns.IsFinite.Name]) is [string closeFloat]
                ? $"{Capitalised(WithArticle(known))} has no function '{name}'. Did you mean '.{closeFloat}()'?"
                : $"{Capitalised(WithArticle(known))} has no function '{name}'. It has '.round()', '.is_nan()' and '.is_finite()'.";
        }
        else if (plain == AgniType.Byte)
        {
            message = NameDistance.Closest(name, [BuiltIns.ToInt.Name]) is [string closeByte]
                ? $"{Capitalised(WithArticle(known))} has no function '{name}'. Did you mean '.{closeByte}()'?"
                : $"{Capitalised(WithArticle(known))} has no function '{name}'. It has '.to_int()'.";
        }
        else
        {
            message = $"{Capitalised(WithArticle(known))} has no function named '{name}'.";
        }

        Report(DiagnosticCodes.UnknownName, nameToken.Span, message);
    }

    private AgniType CheckIfValue(SyntaxNode ifExpression, AgniType? expected)
    {
        foreach (SyntaxNode condition in Conditions(ifExpression))
        {
            CheckCondition(condition, "if");
        }

        var branches = new List<(AgniType Type, SyntaxNode? Value)>();
        foreach (SyntaxNode block in BranchBlocks(ifExpression))
        {
            if (block.Kind != SyntaxKind.Block)
            {
                branches.Add((AgniType.Error, null));
                continue;
            }

            AgniType? hint = expected ?? branches.FirstOrDefault(b => !b.Type.IsError).Type;
            if (expected is null)
            {
                MarkSoftTail(block, hint);
            }

            (AgniType? type, SyntaxNode? value) = CheckValueBlock(block, hint);
            if (type is not null)
            {
                branches.Add((type, value));
            }
        }

        if (ifExpression.ChildNode(SyntaxKind.ElseClause) is null)
        {
            if (ifExpression.ChildNode(SyntaxKind.Block) is { FirstToken.IsMissing: true })
            {
                return AgniType.Error;
            }

            SyntaxToken keyword = ifExpression.FirstToken;
            Report(
                DiagnosticCodes.IfWithoutElseHasNoValue,
                keyword.Span,
                "This 'if' is used as a value but has no 'else', so there is no value when the condition is false. Add an 'else' block.");
            return AgniType.Error;
        }

        if (branches.Count == 0)
        {
            if (IfAlwaysLeaves(ifExpression))
            {
                Report(
                    DiagnosticCodes.NoValueToUse,
                    ifExpression.FirstToken.Span,
                    "This 'if' is used as a value, but it never gives one: every block leaves with 'return', 'break' or 'continue' first. Write the 'if' as a statement on a line of its own.");
            }

            return AgniType.Error;
        }

        AgniType result = branches.FirstOrDefault(b => !b.Type.IsError).Type ?? AgniType.Error;
        if (result.IsError)
        {
            return AgniType.Error;
        }

        string giver = "The first branch";
        bool adoptedExpected = false;
        if ((ExpectedCoversAll(expected, branches.Select(b => b.Type)) ?? PlainJoin(branches.Select(b => b.Type))) is { } joined)
        {
            result = joined;
        }

        if (result == AgniType.IntType
            && expected is { IsError: false, Plain: var expectedPlain } && expectedPlain == AgniType.Byte
            && branches.Any(b => b.Type.Plain == AgniType.Byte || (b.Type == AgniType.IntType && b.Value is not null && IsWrittenWholeNumber(b.Value))))
        {
            result = expected;
            adoptedExpected = true;
        }
        else if (result == AgniType.IntType && branches.Any(b => b.Type.Plain == AgniType.Byte)
            && branches.All(b => b.Type.IsError || b.Type.Plain == AgniType.Byte || (b.Type == AgniType.IntType && b.Value is not null && IsWrittenWholeNumber(b.Value))))
        {
            result = AgniType.Byte;
            giver = "A branch";
        }

        bool branchBroken = false;
        foreach ((AgniType type, SyntaxNode? value) in branches)
        {
            if (type.IsError || RangeFits(result, type) || WidensTo(result, type))
            {
                continue;
            }

            string branchContext = adoptedExpected
                ? $"{Capitalised(WithShownArticle(result))} is expected here"
                : $"{giver} of this 'if' gives {ShownType(result)}, so every branch must";
            if (result.Plain == AgniType.Byte && type == AgniType.IntType && value is not null && IsWrittenWholeNumber(value))
            {
                if (!ExpectType(result, type, value, branchContext) || TypeOfRecorded(value)?.Plain != AgniType.Byte)
                {
                    branchBroken = true;
                }

                continue;
            }

            SyntaxNode at = value ?? ifExpression;
            if (!ExpectType(result, type, at, branchContext))
            {
                branchBroken = true;
            }
        }

        return branchBroken ? AgniType.Error : result;
    }

    private (AgniType? Type, SyntaxNode? Value) CheckValueBlock(SyntaxNode block, AgniType? expected)
    {
        Scope outer = _scope;
        SyntaxNode? outerBlock = _currentBlock;
        _scope = new Scope(ScopeKind.Block, outer);
        _currentBlock = block;
        SyntaxNode[] statements = [.. TreeReader.Statements(block)];
        for (int i = 0; i < statements.Length - 1; i++)
        {
            CheckStatement(statements[i]);
        }

        (AgniType? Type, SyntaxNode? Value) result = (AgniType.Nothing, null);
        if (statements.Length > 0)
        {
            SyntaxNode last = statements[^1];
            if (last.Kind == SyntaxKind.ExpressionStatement && TreeReader.FirstExpression(last) is { Kind: SyntaxKind.IfExpression } inner
                && IfAlwaysLeaves(inner))
            {
                CheckIfStatement(inner);
                result = (null, null);
            }
            else if (last.Kind == SyntaxKind.ExpressionStatement && TreeReader.FirstExpression(last) is { } value)
            {
                result = TreeReader.IsAlreadyReported(value) ? (AgniType.Error, value) : (CheckValueOrNothing(value, expected), value);
            }
            else if (last.Kind == SyntaxKind.WithStatement)
            {
                result = CheckWithTail(last, expected);
            }
            else
            {
                CheckStatement(last);
                if (last.Kind is SyntaxKind.ReturnStatement or SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement
                    or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens)
                {
                    result = (null, null);
                }
            }
        }

        ReportLinesThatNeverRun(block);
        _scope = outer;
        _currentBlock = outerBlock;
        return result;
    }
}
