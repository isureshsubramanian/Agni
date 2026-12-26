using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreExpression LowerValue(SyntaxNode expression, List<CoreStatement> into)
    {
        Lowered lowered = LowerPart(expression);
        into.AddRange(lowered.Prelude);
        return lowered.Value;
    }

    private Lowered LowerPart(SyntaxNode expression)
    {
        var prelude = new List<CoreStatement>();
        CoreExpression value = Compute(expression, prelude);
        return new Lowered(prelude, value);
    }

    private CoreExpression ComputePlain(SyntaxNode expression, List<CoreStatement> into)
    {
        switch (expression.Kind)
        {
            case SyntaxKind.ParenthesizedExpression:
                return Compute(Expression(expression), into);
            case SyntaxKind.LinkExpression:
                return LowerLink(expression, into);
            case SyntaxKind.LiteralExpression or SyntaxKind.TextExpression when WebAddressReader.IsWebAddress(expression):
                return LowerWebAddress(expression, into);
            case SyntaxKind.LiteralExpression when _file.TypeOf(expression) == AgniType.Byte:
                return new CoreConstant(CoreType.Byte, checked((byte)expression.ChildTokens().First().Token.IntegerValue), expression.Span);
            case SyntaxKind.LiteralExpression:
                return Literal(expression.ChildTokens().First(), negated: false, expression.Span);
            case SyntaxKind.TextExpression:
                return LowerText(expression, into);
            case SyntaxKind.NameExpression:
                return ReadName(expression);
            case SyntaxKind.BinaryExpression:
                return LowerBinary(expression, into);
            case SyntaxKind.UnaryExpression:
                return LowerUnary(expression, into);
            case SyntaxKind.CallExpression:
                return LowerCall(expression, into);
            case SyntaxKind.IfExpression:
                return LowerIfValue(expression, into);
            case SyntaxKind.FieldAccessExpression when _file.SymbolOf(expression) is CaseSymbol made:
                return new CoreConstruct(Names.TypeOf(made.Owner.Type), made.Name, [], expression.Span);
            case SyntaxKind.FieldAccessExpression when _file.SymbolOf(expression) is not FieldSymbol:
                return LowerLength(expression, into);
            case SyntaxKind.FieldAccessExpression:
                return LowerFieldRead(expression, into);
            case SyntaxKind.ListExpression:
                return LowerList(expression, into);
            case SyntaxKind.MapExpression:
                return LowerMap(expression, into);
            case SyntaxKind.IndexExpression:
                return LowerIndex(expression, into);
            case SyntaxKind.MatchExpression:
                return LowerMatchValue(expression, into);
            case SyntaxKind.WithExpression:
                return LowerWithValue(expression, into);
            case SyntaxKind.OldExpression:
                return ReadOld(expression);
            case SyntaxKind.FunctionExpression:
                return LowerInline(expression, into);
            case SyntaxKind.QuantifierExpression:
                return LowerQuantifier(expression, into);
            case SyntaxKind.TryExpression:
                return LowerTry(expression, into) ?? throw Unexpected(expression, "passes on a failure but its success gives nothing, so it has no value");
            default:
                throw Unexpected(expression, "is not part of the core form");
        }
    }

    private static CoreConstant Literal(SyntaxToken token, bool negated, TextSpan span) => token.Kind switch
    {
        TokenKind.IntegerLiteral => new CoreConstant(
            CoreType.IntType,
            negated ? unchecked(-(long)token.Token.IntegerValue) : unchecked((long)token.Token.IntegerValue),
            span),
        TokenKind.FloatLiteral => new CoreConstant(CoreType.FloatType, negated ? -token.Token.FloatValue : token.Token.FloatValue, span),
        TokenKind.TextLiteral => new CoreConstant(CoreType.Text, token.Token.TextValue ?? string.Empty, span),
        TokenKind.TrueKeyword => new CoreConstant(CoreType.Bool, true, span),
        TokenKind.FalseKeyword => new CoreConstant(CoreType.Bool, false, span),
        _ => throw new NotSupportedException($"The literal {token.Kind} at {token.Span} has no core form."),
    };

    private static CoreExpression AsText(CoreExpression value, TextSpan span) =>
        value.Type == CoreType.Text
            ? value
            : value.Type.IsData || value.Type.IsComposite
                ? new CoreCall(TextHelperName(value.Type), [value], CoreType.Text, span) { TypeArguments = CoreLowering.ParametersIn(value.Type) }
                : new CorePrimitive(CoreOperation.TextOf, [value], CoreType.Text, span);

    private CorePrimitive AsInterfaceText(CoreExpression value, TextSpan span)
    {
        string aliases = string.Join('\n', _file.ForeignTypeNames.Select(pair => pair.ClrName + "=" + pair.AgniName));
        return new CorePrimitive(CoreOperation.TextOf, [value, new CoreConstant(CoreType.Text, aliases, span)], CoreType.Text, span);
    }

    private CoreExpression LowerText(SyntaxNode text, List<CoreStatement> into)
    {
        var parts = new List<Lowered>();
        foreach (SyntaxElement child in text.Children)
        {
            if (child is SyntaxToken { Kind: TokenKind.TextStart or TokenKind.TextMiddle or TokenKind.TextEnd } piece)
            {
                if (!string.IsNullOrEmpty(piece.Token.TextValue))
                {
                    parts.Add(new Lowered([], new CoreConstant(CoreType.Text, piece.Token.TextValue, piece.Span)));
                }
            }
            else if (child is SyntaxNode { Kind: SyntaxKind.TextHole } hole)
            {
                SyntaxNode inserted = Expression(hole);
                Lowered part = LowerPart(inserted);
                CoreExpression shown = CollectionTypes.MayPrintInterface(_file.TypeOf(inserted))
                    ? AsInterfaceText(part.Value, inserted.Span)
                    : AsText(part.Value, inserted.Span);
                parts.Add(new Lowered(part.Prelude, shown));
            }
        }

        List<CoreExpression> values = Combine(parts, into);
        return values.Count switch
        {
            0 => new CoreConstant(CoreType.Text, string.Empty, text.Span),
            1 => values[0],
            _ => new CorePrimitive(CoreOperation.Concat, values, CoreType.Text, text.Span),
        };
    }

    private CoreExpression LowerUnary(SyntaxNode expression, List<CoreStatement> into)
    {
        var unary = new UnarySyntax(expression);
        SyntaxToken op = unary.Operator;
        if (op.Kind == TokenKind.FrozenKeyword)
        {
            return Compute(unary.Operand, into);
        }

        if (op.Kind == TokenKind.AwaitKeyword)
        {
            return LowerAwait(expression, unary.Operand, into);
        }

        if (_file.TypeOf(expression) == AgniType.Byte)
        {
            return new CoreConstant(CoreType.Byte, (byte)0, expression.Span);
        }

        if (op.Kind == TokenKind.Minus && unary.Operand.Kind == SyntaxKind.LiteralExpression
            && unary.Operand.ChildTokens().First() is { Kind: TokenKind.IntegerLiteral or TokenKind.FloatLiteral } number)
        {
            return Literal(number, negated: true, expression.Span);
        }

        CoreExpression operand = LowerValue(unary.Operand, into);
        CoreOperation operation = op.Kind switch
        {
            TokenKind.NotKeyword => CoreOperation.Not,
            TokenKind.Tilde => CoreOperation.BitNot,
            TokenKind.Minus when operand.Type == CoreType.FloatType => CoreOperation.NegateFloat,
            TokenKind.Minus => CoreOperation.NegateInt,
            _ => throw Unexpected(expression, "uses an operator that has no core form"),
        };
        return new CorePrimitive(operation, [operand], operand.Type, op.Span);
    }

    private CoreExpression LowerBinary(SyntaxNode expression, List<CoreStatement> into)
    {
        var binary = new BinarySyntax(expression);
        SyntaxToken op = binary.Operator;
        if (op.Kind is TokenKind.AndKeyword or TokenKind.OrKeyword)
        {
            return LowerShortCircuit(expression, binary, op.Kind == TokenKind.AndKeyword, into);
        }

        List<CoreExpression> operands = Combine([LowerPart(binary.Left), LowerPart(binary.Right)], into);
        CoreType operandType = operands[0].Type;
        CoreOperation? comparison = op.Kind switch
        {
            TokenKind.EqualEqual => CoreOperation.Equal,
            TokenKind.BangEqual => CoreOperation.NotEqual,
            TokenKind.Less => CoreOperation.Less,
            TokenKind.LessEqual => CoreOperation.LessEqual,
            TokenKind.Greater => CoreOperation.Greater,
            TokenKind.GreaterEqual => CoreOperation.GreaterEqual,
            _ => null,
        };
        if (comparison is CoreOperation.Equal or CoreOperation.NotEqual && (operandType.IsData || operandType.IsComposite))
        {
            return DataEquality(operands, comparison == CoreOperation.NotEqual, op.Span);
        }

        if (comparison is { } compare)
        {
            return OrderedWebValues(binary, compare, operands, op.Span) ?? new CorePrimitive(compare, operands, CoreType.Bool, op.Span);
        }

        CoreOperation operation = Arithmetic(op, operandType, expression);
        return new CorePrimitive(operation, operands, operandType, op.Span);
    }

    private static CoreOperation Arithmetic(SyntaxToken op, CoreType type, SyntaxNode at)
    {
        bool isFloat = type == CoreType.FloatType;
        return op.Kind switch
        {
            TokenKind.Plus or TokenKind.PlusEqual => isFloat ? CoreOperation.AddFloat : CoreOperation.AddInt,
            TokenKind.Minus or TokenKind.MinusEqual => isFloat ? CoreOperation.SubtractFloat : CoreOperation.SubtractInt,
            TokenKind.Star or TokenKind.StarEqual => isFloat ? CoreOperation.MultiplyFloat : CoreOperation.MultiplyInt,
            TokenKind.Slash or TokenKind.SlashEqual => isFloat ? CoreOperation.DivideFloat : CoreOperation.DivideInt,
            TokenKind.Percent or TokenKind.PercentEqual => isFloat ? CoreOperation.RemainderFloat : CoreOperation.RemainderInt,
            TokenKind.Ampersand => CoreOperation.BitAnd,
            TokenKind.Bar => CoreOperation.BitOr,
            TokenKind.Caret => CoreOperation.BitXor,
            TokenKind.LessLess => CoreOperation.ShiftLeft,
            TokenKind.GreaterGreater => CoreOperation.ShiftRight,
            _ => throw Unexpected(at, $"uses the operator {op.Kind}, which has no core form"),
        };
    }

    private CoreExpression LowerShortCircuit(SyntaxNode expression, BinarySyntax binary, bool isAnd, List<CoreStatement> into)
    {
        CoreExpression left = LowerValue(binary.Left, into);
        Lowered right = LowerPart(binary.Right);
        var fixedSide = new CoreConstant(CoreType.Bool, !isAnd, binary.Operator.Span);
        if (right.Prelude.Count == 0)
        {
            return isAnd
                ? new CoreChoose(left, right.Value, fixedSide, expression.Span)
                : new CoreChoose(left, fixedSide, right.Value, expression.Span);
        }

        CoreLocal result = Temporary(CoreType.Bool, expression.Span);
        into.Add(Set(result, left, binary.Left.Span));
        var evaluateRight = new List<CoreStatement>(right.Prelude) { Set(result, right.Value, binary.Right.Span) };
        into.Add(isAnd
            ? new CoreIf(new CoreRead(result, expression.Span), evaluateRight, [], expression.Span)
            : new CoreIf(new CoreRead(result, expression.Span), [], evaluateRight, expression.Span));
        return new CoreRead(result, expression.Span);
    }

    private CoreExpression LowerCall(SyntaxNode call, List<CoreStatement> into)
    {
        if (_file.DatabaseCalls.TryGetValue(call, out DatabaseCall? database))
        {
            return LowerDatabaseChoice(call, database, into);
        }

        if (_file.JsonCalls.TryGetValue(call, out JsonCall? json))
        {
            return LowerJson(call, json, into);
        }

        if (_file.SettingsCalls.TryGetValue(call, out SettingsCall? settings))
        {
            return LowerSettings(call, settings);
        }

        if (LowerFileCall(call, into) is { } fileCall)
        {
            return fileCall;
        }

        if (_file.WebCalls.Tests.Calls.TryGetValue(call, out WebTestUse? test))
        {
            return LowerWebTest(call, test, into);
        }

        var syntax = new CallSyntax(call);
        if (_file.SymbolOf(call) is CaseSymbol made)
        {
            return LowerConstruction(call, made, into);
        }

        if (MemberOf(_file.SymbolOf(call)) is { } member)
        {
            return LowerMemberCall(call, member, into);
        }

        FunctionSymbol function = _file.SymbolOf(call) as FunctionSymbol ?? throw Unexpected(call, "calls no known function");
        if (function.InterfaceOwner is { } iface)
        {
            return LowerInterfaceCall(call, function, iface, into);
        }

        if (function == AccountTypes.Has)
        {
            return LowerUserHas(call, syntax, into);
        }

        if (function == BuiltIns.OrErr)
        {
            return LowerOrErr(call, syntax, into);
        }

        if (function == BuiltIns.Unwrap && _file.TypeOf(new FieldAccessSyntax(syntax.Callee).Target).Kind == TypeKind.Result)
        {
            return LowerUnwrapResult(call, new FieldAccessSyntax(syntax.Callee), into);
        }

        if (function.ValueOf is not null)
        {
            return LowerValueCall(call, function, into);
        }

        if (function.Collection == CollectionOperation.SetMake)
        {
            CoreExpression items = LowerValue(syntax.Arguments.First().Value, into);
            return new CorePrimitive(CoreOperation.SetMake, [items], TypeOf(call), syntax.Callee.Span);
        }

        if (function.Collection != CollectionOperation.None)
        {
            return LowerCollectionCall(call, function, into);
        }

        if (TextMethods.All.Contains(function))
        {
            return LowerTextCall(call, function, into);
        }

        if (function == BuiltIns.Unwrap)
        {
            return LowerUnwrap(call, new FieldAccessSyntax(syntax.Callee), into);
        }

        if (WebValueFunctions.ConvertedType(function) is { } checkedType)
        {
            return LowerWebValueConversion(call, checkedType, into);
        }

        if (ReferenceEquals(function, PageNames.Cut))
        {
            return LowerPageCut(call, into);
        }

        CoreType type = function.IsGeneric ? TypeOf(call) : Names.TypeOf(function.ReturnType);
        if (syntax.Callee.Kind == SyntaxKind.FieldAccessExpression && function.IsBuiltIn)
        {
            var access = new FieldAccessSyntax(syntax.Callee);

            CoreExpression receiver = LowerValue(access.Target, into);
            CoreOperation operation = receiver.Type.Kind == CoreTypeKind.Seq && function.Name == BuiltIns.ToListName
                ? CoreOperation.SequenceToList
                : function == BuiltIns.Round ? CoreOperation.RoundToInt
                : function == BuiltIns.ToFloat ? CoreOperation.IntToFloat
                : function == BuiltIns.ToInt ? CoreOperation.ByteToInt
                : function == BuiltIns.IsNaN ? CoreOperation.FloatIsNaN
                : function == BuiltIns.IsFinite ? CoreOperation.FloatIsFinite
                : throw Unexpected(call, $"calls the method '{function.Name}', which has no core form");
            return new CorePrimitive(operation, [receiver], type, access.Name.Span);
        }

        var parts = new List<Lowered>();
        var writeBacks = new List<WriteBack>();
        int index = 0;
        foreach (ArgumentSyntax argument in syntax.Arguments)
        {
            parts.Add(LowerArgument(argument, function, index++, writeBacks));
        }

        List<CoreExpression> arguments = Combine(parts, into);
        if (function == BuiltIns.Print)
        {
            CoreExpression value = arguments.Single();
            return new CorePrimitive(CoreOperation.Print,
                [value.Type == CoreType.Text ? value : AsInterfaceText(value, value.Span)], CoreType.Nothing, call.Span);
        }

        if (function == BuiltIns.CompareText)
        {
            return new CorePrimitive(CoreOperation.CompareText, arguments, CoreType.IntType, call.Span);
        }

        if (function == BuiltIns.Sort)
        {
            return new CorePrimitive(CoreOperation.ListSort, arguments, type, call.Span);
        }

        if (NamedProperties.IsProperty(function))
        {
            CoreType item = arguments[0].Type.Arguments[0];
            if (item.HoldsTypeParameter)
            {
                CoreOperation operation = function == NamedProperties.IsSorted ? CoreOperation.ListIsSorted : CoreOperation.ListSameItemsGeneric;
                return new CorePrimitive(operation, arguments, CoreType.Bool, call.Span);
            }

            return new CoreCall(CoreNamedProperties.FunctionName(function.Name, item), arguments, CoreType.Bool, call.Span);
        }

        if (WebValueFunctions.IsWebValueFunction(function))
        {
            return LowerWebValueCall(call, function, arguments);
        }

        if (WebSiteNames.IsServe(function))
        {
            return new CorePrimitive(CoreOperation.WebServe, arguments, CoreType.Nothing, call.Span);
        }

        if (WebLogNames.IsLog(function))
        {
            return LowerLog(syntax, arguments, call.Span);
        }

        if (function.IsBuiltIn)
        {
            throw Unexpected(call, $"calls the built-in '{function.Name}', which has no core form");
        }

        if (function.Foreign is { } binding)
        {
            return ForeignLowering.Lower(binding, function.TypeParameters, _file.TypeArgumentsOf(call), Names, arguments, call.Span);
        }

        CoreType[] typeArguments = [.. _file.TypeArgumentsOf(call).Select(Names.TypeOf)];
        string target = SpecializeNothing(function, typeArguments);
        arguments = CheckRequires(function, target, arguments, call.Span, into, typeArguments);
        return FinishCall(new CoreCall(target, arguments, type, call.Span) { TypeArguments = typeArguments }, writeBacks, into);
    }

    private CoreExpression LowerIfValue(SyntaxNode ifExpression, List<CoreStatement> into)
    {
        CoreType type = TypeOf(ifExpression);
        List<Branch> branches = Branches(ifExpression);
        SyntaxNode elseBody = new IfSyntax(ifExpression).ElseBody ?? throw Unexpected(ifExpression, "is used as a value but has no 'else'");
        var conditions = new List<Lowered>();
        var arms = new List<ValueBlock>();
        foreach (Branch branch in branches)
        {
            conditions.Add(LowerPart(branch.Condition));
            arms.Add(LowerValueBlock(branch.Body));
        }

        ValueBlock last = LowerValueBlock(elseBody);
        bool simple = conditions.Skip(1).All(c => c.Prelude.Count == 0)
            && arms.Append(last).All(a => a.Statements.Count == 0 && a.Value is not null);
        if (simple)
        {
            into.AddRange(conditions[0].Prelude);
            CoreExpression chosen = last.Value!;
            for (int i = branches.Count - 1; i >= 0; i--)
            {
                chosen = new CoreChoose(conditions[i].Value, arms[i].Value!, chosen, branches[i].Span);
            }

            return chosen;
        }

        CoreLocal result = Temporary(type, ifExpression.Span);
        List<CoreStatement> otherwise = Finish(last, result, elseBody);
        for (int i = branches.Count - 1; i >= 0; i--)
        {
            var step = new List<CoreStatement>();
            if (i > 0)
            {
                step.AddRange(conditions[i].Prelude);
            }

            step.Add(new CoreIf(conditions[i].Value, Finish(arms[i], result, branches[i].Body), otherwise, branches[i].Span));
            otherwise = step;
        }

        into.AddRange(conditions[0].Prelude);
        into.AddRange(otherwise);
        return new CoreRead(result, ifExpression.Span);
    }

    private static List<CoreStatement> Finish(ValueBlock block, CoreLocal result, SyntaxNode body)
    {
        var statements = new List<CoreStatement>(block.Statements);
        if (block.Value is not null)
        {
            statements.Add(Set(result, block.Value, block.ValueSpan ?? body.Span));
        }

        return statements;
    }

    private ValueBlock LowerValueBlock(SyntaxNode block)
    {
        SyntaxNode[] statements = [.. new BlockSyntax(block).Statements];
        if (statements.Length == 0)
        {
            throw Unexpected(block, "is an empty block used as a value");
        }

        var lowered = new List<CoreStatement>();
        for (int i = 0; i < statements.Length - 1; i++)
        {
            LowerStatement(statements[i], lowered);
        }

        SyntaxNode final = statements[^1];
        if (final.Kind == SyntaxKind.ExpressionStatement && FirstExpression(final) is { } value
            && _file.TypeOf(value).Kind is not (TypeKind.Error or TypeKind.Nothing))
        {
            CoreExpression result = LowerValue(value, lowered);
            return new ValueBlock(lowered, result, value.Span);
        }

        if (final.Kind == SyntaxKind.WithStatement && _file.TypeOf(final).Kind is not (TypeKind.Error or TypeKind.Nothing))
        {
            CoreRead given = LowerWithValue(final, lowered);
            return new ValueBlock(lowered, given, final.Span);
        }

        LowerStatement(final, lowered);
        return new ValueBlock(lowered, null, null);
    }

    private List<CoreExpression> Combine(List<Lowered> parts, List<CoreStatement> into)
    {
        var values = new List<CoreExpression>();
        foreach (Lowered part in parts)
        {
            if (part.Prelude.Count > 0)
            {
                for (int i = 0; i < values.Count; i++)
                {
                    if (!IsStable(values[i]))
                    {
                        CoreLocal spill = Temporary(values[i].Type, values[i].Span);
                        into.Add(Set(spill, values[i], values[i].Span));
                        values[i] = new CoreRead(spill, values[i].Span);
                    }
                }

                into.AddRange(part.Prelude);
            }

            values.Add(part.Value);
        }

        return values;
    }

    private static bool IsStable(CoreExpression expression) =>
        expression is CoreConstant || expression is CoreRead { Local.IsChangeable: false } || expression is CoreRef;

    private sealed record Lowered(List<CoreStatement> Prelude, CoreExpression Value);

    private sealed record ValueBlock(List<CoreStatement> Statements, CoreExpression? Value, TextSpan? ValueSpan);
}
