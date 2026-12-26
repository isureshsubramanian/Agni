using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private CoreLocal? _receiver;

    public CoreFunction LowerMember(MemberFunction member)
    {
        SyntaxNode node = member.Declaration;
        FunctionSymbol function = member.Function;
        _owner = Names.Member(member);
        var receiver = new CoreLocal(_locals.Count, "$self", Names.TypeOf(member.Owner.Type), function.ChangesOwner && !member.Owner.IsKeeper ? CoreLocalKind.MutParameter : CoreLocalKind.Parameter, member.Owner.NameSpan);
        _locals.Add(receiver);
        _receiver = receiver;
        var parameters = new List<CoreLocal> { receiver };
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            parameters.Add(Declare(parameter, KindOf(parameter)));
        }

        CoreType returnType = Names.TypeOf(function.ReturnType);
        List<CoreStatement> prologue = StartEnsures(function, _owner, member.Owner.TypeParameters);
        _typeParameters = _ownTypeArguments;
        AddInheritedEnsures(function, parameters, prologue);
        List<CoreStatement> statements = FinishEnsures(prologue, LowerBody(new FunctionSyntax(node).Body, returnType), parameters, returnType);
        List<CoreStatement> entry = function.IsPublic
            ? EntryFor([(member.Owner.Type, receiver, function.NameSpan), .. function.Parameters.Select((p, i) => (p.Type, parameters[i + 1], p.NameSpan))])
            : [];
        CheckInheritedRequires(function, parameters.Select(p => (CoreExpression)new CoreRead(p, p.Span)).ToList(), function.NameSpan, entry);
        List<CoreStatement> sequenceEntry = returnType.Kind == CoreTypeKind.Seq
            ? LowerSequenceEntryChecks(function, _owner, parameters)
            : [];
        if (returnType.Kind != CoreTypeKind.Seq)
        {
            AddPublicRequiresEntryChecks(function, parameters, entry);
        }

        List<CoreStatement> callback = !function.IsPublic && returnType.Kind != CoreTypeKind.Seq
            ? EntryFor([(member.Owner.Type, receiver, function.NameSpan), .. function.Parameters.Select((p, i) => (p.Type, parameters[i + 1], p.NameSpan))])
            : [];

        return new CoreFunction(
            _owner,
            CoreFunctionKind.Function,
            function.IsPublic,
            parameters,
            returnType,
            [.. _locals],
            statements,
            node.Span,
            function.NameSpan)
        {
            MakesTestSecret = _makesTestSecret,
            IsRecordFunction = !member.Owner.IsKeeper && !member.Owner.IsChoice,
            IsAsync = function.IsAsync,
            IsSequence = returnType.Kind == CoreTypeKind.Seq,
            SequenceEntryChecks = sequenceEntry,
            TypeParameters = _ownTypeArguments,
            Promises = Describe(_file, function, _owner, Names),
            InheritedPromises = DescribeInherited(function),
            Decreases = LowerFunctionDecreases(node, function),
            EntryChecks = entry,
            CallbackChecks = callback,
        };
    }

    private CoreExpression ReadName(SyntaxNode expression) => ReadPromiseName(expression) ?? ReadSymbol(expression);

    private CoreExpression ReadSymbol(SyntaxNode expression) => _file.SymbolOf(expression) switch
    {
        CaseSymbol made => new CoreConstruct(Names.TypeOf(made.Owner.Type), made.Name, [], expression.Span),
        FunctionSymbol function => NamedFunctionValue(expression, function),
        FieldSymbol field when _keeperFields?.Invoke(field, expression.Span) is { } given => given,
        FieldSymbol field when _receiver is not null && IsKeeperField(field) => KeeperGet(new CoreRead(_receiver, expression.Span), field, expression.Span),
        FieldSymbol field when _receiver is not null => new CoreGetField(
            new CoreRead(_receiver, expression.Span),
            field.Owner.Name,
            field.Index,
            Names.TypeOf(field.Type),
            expression.Span),
        _ => new CoreRead(LocalOf(expression), expression.Span),
    };

    private CoreExpression LowerFieldRead(SyntaxNode expression, List<CoreStatement> into)
    {
        FieldSymbol field = _file.SymbolOf(expression) as FieldSymbol ?? throw Unexpected(expression, "reads no known field");
        var access = new FieldAccessSyntax(expression);
        CoreExpression target = LowerValue(access.Target, into);
        if (IsKeeperField(field))
        {
            return KeeperGet(target, field, expression.Span);
        }

        return new CoreGetField(target, field.Owner.Name, field.Index, Names.TypeOf(field.Type), expression.Span);
    }

    private CoreExpression LowerConstruction(SyntaxNode call, CaseSymbol made, List<CoreStatement> into)
    {
        if (made.Owner.Definition.IsKeeper)
        {
            return LowerKeeperMake(call, made, into);
        }

        CoreType type = Names.TypeOf(made.Owner.Type);
        if (BuiltInTypes.IsOkWithoutValue(made) == false && made.Owner.Type.Kind == TypeKind.Result
            && made.Name == BuiltInTypes.Ok && type.Arguments[0] == CoreType.Nothing)
        {
            LowerEffect(new CallSyntax(call).Arguments.Single().Value, call.Span, into);
            return new CoreConstruct(type, made.Name, [], call.Span);
        }

        var parts = new List<Lowered>();
        foreach (ArgumentSyntax argument in new CallSyntax(call).Arguments)
        {
            parts.Add(LowerPart(argument.Value));
        }

        List<CoreExpression> values = Combine(parts, into);
        return new CoreConstruct(type, made.Name, values, call.Span);
    }

    private MemberFunction? MemberOf(Symbol? symbol) =>
        symbol is FunctionSymbol function
            ? (Names.FileOf(function) ?? _file).DataTypes.SelectMany(d => d.Members).FirstOrDefault(m => ReferenceEquals(m.Function, function))
                ?? Names.MemberOf(function)
            : null;

    private CoreExpression LowerMemberCall(SyntaxNode call, MemberFunction member, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        var writeBacks = new List<WriteBack>();
        var parts = new List<Lowered>();
        if (syntax.Callee.Kind == SyntaxKind.FieldAccessExpression)
        {
            SyntaxNode target = new FieldAccessSyntax(syntax.Callee).Target;
            parts.Add(member.Function.ChangesOwner && !member.Owner.IsKeeper ? LowerChangedPlace(target, writeBacks) : LowerPart(target));
        }
        else
        {
            CoreLocal receiver = _receiver ?? throw Unexpected(call, "calls a record's function by its bare name outside the record");
            parts.Add(new Lowered([], member.Function.ChangesOwner && !member.Owner.IsKeeper ? new CoreRef(receiver, syntax.Callee.Span) : new CoreRead(receiver, syntax.Callee.Span)));
        }

        int index = 0;
        foreach (ArgumentSyntax argument in syntax.Arguments)
        {
            parts.Add(LowerArgument(argument, member.Function, index++, writeBacks));
        }

        List<CoreExpression> arguments = Combine(parts, into);
        IReadOnlyList<CoreType> typeArguments = arguments[0].Type.Arguments;
        List<CoreExpression> values = CheckRequires(member.Function, Names.Member(member), arguments, call.Span, into, typeArguments);
        values = CheckInheritedRequires(member.Function, values, call.Span, into);
        return FinishCall(new CoreCall(Names.Member(member), values, TypeOf(call), call.Span) { TypeArguments = typeArguments }, writeBacks, into);
    }

    private static CoreExpression DataEquality(List<CoreExpression> operands, bool negate, TextSpan span)
    {
        CoreExpression same = CoreLowering.Same(operands[0].Type, operands[0], operands[1], span);
        return negate ? new CorePrimitive(CoreOperation.Not, [same], CoreType.Bool, span) : same;
    }

    private static string TextHelperName(CoreType type) => CoreDataNames.TextFunction(type.Name);

    private CoreRead LowerMatchValue(SyntaxNode match, List<CoreStatement> into)
    {
        CoreLocal result = Temporary(TypeOf(match), match.Span);
        LowerMatch(match, into, result);
        return new CoreRead(result, match.Span);
    }

    private void LowerMatchStatement(SyntaxNode match, List<CoreStatement> into) => LowerMatch(match, into, null);

    private void LowerMatch(SyntaxNode match, List<CoreStatement> into, CoreLocal? result)
    {
        SyntaxNode scrutinee = Expression(match);
        CoreExpression value = LowerValue(scrutinee, into);
        CoreLocal subject = Temporary(value.Type, scrutinee.Span);
        into.Add(Set(subject, value, scrutinee.Span));
        SyntaxNode[] arms = [.. match.ChildNode(SyntaxKind.MatchBody)?.ChildNodes().Where(n => n.Kind == SyntaxKind.MatchArm) ?? []];
        List<CoreStatement> otherwise = [];
        for (int i = arms.Length - 1; i >= 0; i--)
        {
            SyntaxNode arm = arms[i];
            var statements = new List<CoreStatement>();
            CoreExpression? condition = arm.Children[0] is SyntaxNode pattern
                ? Test(pattern, new CoreRead(subject, pattern.Span), statements)
                : null;
            SyntaxNode body = arm.Children[^1] as SyntaxNode ?? throw Unexpected(arm, "has no body");
            statements.AddRange(LowerArmBody(body, result));
            otherwise = i == arms.Length - 1 || condition is null
                ? statements
                : [new CoreIf(condition, statements, otherwise, arm.Span)];
        }

        into.AddRange(otherwise);
    }

    private List<CoreStatement> LowerArmBody(SyntaxNode body, CoreLocal? result)
    {
        if (body.Kind == SyntaxKind.Block)
        {
            return result is null ? LowerBlock(body) : Finish(LowerValueBlock(body), result, body);
        }

        var statements = new List<CoreStatement>();
        if (result is not null && body.Kind == SyntaxKind.ExpressionStatement && FirstExpression(body) is { } value
            && _file.TypeOf(value).Kind is not (TypeKind.Error or TypeKind.Nothing))
        {
            CoreExpression lowered = LowerValue(value, statements);
            statements.Add(Set(result, lowered, value.Span));
            return statements;
        }

        LowerStatement(body, statements);
        return statements;
    }

    private CoreExpression? Test(SyntaxNode pattern, CoreExpression value, List<CoreStatement> bindings)
    {
        if (pattern.Kind != SyntaxKind.Pattern || pattern.Children[0] is not SyntaxToken first)
        {
            return null;
        }

        TextSpan at = pattern.Span;
        switch (first.Kind)
        {
            case TokenKind.Name:
                LocalSymbol symbol = _file.SymbolOf(pattern) as LocalSymbol ?? throw Unexpected(pattern, "binds no value");
                CoreLocal local = Declare(symbol, CoreLocalKind.Let);
                bindings.Add(Set(local, value, at));
                return null;
            case TokenKind.IntegerLiteral:
            case TokenKind.Minus:
            case TokenKind.TextLiteral:
                SyntaxToken literal = pattern.ChildTokens().Last();
                CoreConstant constant = value.Type == CoreType.Byte
                    ? new CoreConstant(CoreType.Byte, (byte)literal.Token.IntegerValue, at)
                    : Literal(literal, first.Kind == TokenKind.Minus, at);
                return new CorePrimitive(CoreOperation.Equal, [value, constant], CoreType.Bool, at);
            case TokenKind.TrueKeyword:
                return value;
            case TokenKind.FalseKeyword:
                return new CorePrimitive(CoreOperation.Not, [value], CoreType.Bool, at);
            case TokenKind.TypeName:
                CaseSymbol made = _file.SymbolOf(pattern) as CaseSymbol ?? throw Unexpected(pattern, "names no case");
                CoreExpression? condition = made.Owner.IsChoice ? new CoreIsCase(value, made.Name, at) : null;
                SyntaxNode[] inner = [.. pattern.ChildNode(SyntaxKind.PatternList)?.ChildNodes() ?? []];
                for (int i = 0; i < inner.Length && i < made.Fields.Count; i++)
                {
                    FieldSymbol field = made.Fields[i];
                    CoreType fieldType = Names.TypeOf(field.Type);
                    if (fieldType != CoreType.Nothing)
                    {
                        var read = new CoreGetField(value, made.Name, i, fieldType, inner[i].Span);
                        condition = Both(condition, Test(inner[i], read, bindings), at);
                    }
                }

                return condition;
            default:
                return null;
        }
    }

    private static CoreExpression? Both(CoreExpression? first, CoreExpression? second, TextSpan at) =>
        first is null ? second
        : second is null ? first
        : new CoreChoose(first, second, new CoreConstant(CoreType.Bool, false, at), at);

    private void LowerFieldAssignment(SyntaxNode statement, AssignmentSyntax assignment, SyntaxNode place, List<CoreStatement> into)
    {
        FieldSymbol field = _file.SymbolOf(place) as FieldSymbol ?? throw Unexpected(place, "changes no known field");
        CoreType type = Names.TypeOf(field.Type);
        SyntaxToken op = assignment.Operator;
        CoreExpression changed;
        if (op.Kind == TokenKind.Equal)
        {
            changed = LowerValue(assignment.Value, into);
        }
        else
        {
            List<CoreExpression> values = Combine([new Lowered([], ReadPlace(place)), LowerPart(assignment.Value)], into);
            changed = CheckedRange(place, new CorePrimitive(Arithmetic(op, type, statement), values, type, op.Span), into);
        }

        Rebuild(place, IsStable(changed) ? changed : Hold(changed, statement.Span, into), statement.Span, into);
    }

    private CoreExpression ReadPlace(SyntaxNode node)
    {
        SyntaxNode place = Unwrap(node);
        if (place.Kind != SyntaxKind.FieldAccessExpression)
        {
            return ReadName(place);
        }

        FieldSymbol field = _file.SymbolOf(place) as FieldSymbol ?? throw Unexpected(place, "reads no known field");
        if (IsKeeperField(field))
        {
            return KeeperGet(ReadPlace(new FieldAccessSyntax(place).Target), field, place.Span);
        }

        return new CoreGetField(
            ReadPlace(new FieldAccessSyntax(place).Target),
            field.Owner.Name,
            field.Index,
            Names.TypeOf(field.Type),
            place.Span);
    }

    private void Rebuild(SyntaxNode place, CoreExpression changed, TextSpan span, List<CoreStatement> into)
    {
        FieldSymbol field = _file.SymbolOf(place) as FieldSymbol ?? throw Unexpected(place, "changes no known field");
        SyntaxNode target = Unwrap(new FieldAccessSyntax(place).Target);
        if (IsKeeperField(field))
        {
            into.Add(KeeperSet(ReadPlace(target), field, changed, span));
            return;
        }

        CaseSymbol made = field.Owner;
        CoreExpression current = ReadPlace(target);
        var fields = new List<CoreExpression>();
        for (int i = 0; i < made.Fields.Count; i++)
        {
            fields.Add(i == field.Index
                ? changed
                : new CoreGetField(current, made.Name, i, Names.TypeOf(made.Fields[i].Type), place.Span));
        }

        var rebuilt = new CoreConstruct(Names.TypeOf(made.Owner.Type), made.Name, fields, span);
        if (target.Kind == SyntaxKind.FieldAccessExpression)
        {
            Rebuild(target, rebuilt, span, into);
        }
        else
        {
            StoreName(target, rebuilt, span, into);
        }
    }
}
