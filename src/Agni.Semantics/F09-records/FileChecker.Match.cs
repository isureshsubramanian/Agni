using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const int MissingCaseLimit = 12;
    private readonly HashSet<SyntaxNode> _exhaustiveMatches = new(ReferenceEqualityComparer.Instance);

    private AgniType CheckMatchValue(SyntaxNode match, AgniType? expected) => CheckMatch(match, asValue: true, finalLine: false, expected);

    private void CheckMatchStatement(SyntaxNode statement, SyntaxNode match)
    {
        if (statement == _finalStatementOfValueFunction && !MatchAlwaysReturns(match))
        {
            _types[match] = CheckMatch(match, asValue: true, finalLine: true, _body?.ReturnType);
            return;
        }

        CheckMatch(match, asValue: false, finalLine: false, null);
        _types[match] = AgniType.Nothing;
    }

    internal static IEnumerable<SyntaxNode> MatchArms(SyntaxNode match) =>
        match.ChildNode(SyntaxKind.MatchBody)?.ChildNodes().Where(n => n.Kind == SyntaxKind.MatchArm) ?? [];

    internal static SyntaxNode? ArmPattern(SyntaxNode arm) =>
        arm.Children[0] as SyntaxNode;

    internal static SyntaxNode? ArmBody(SyntaxNode arm) =>
        arm.Children.Count > 2 ? arm.Children[^1] as SyntaxNode : null;

    private bool ArmIsBroken(SyntaxNode match, SyntaxNode arm)
    {
        if (_broken.Contains(arm))
        {
            return true;
        }

        IReadOnlyList<SyntaxElement> siblings = match.ChildNode(SyntaxKind.MatchBody)?.Children ?? [];
        for (int i = 0; i + 1 < siblings.Count; i++)
        {
            if (ReferenceEquals(siblings[i], arm))
            {
                return siblings[i + 1] is SyntaxNode { Kind: SyntaxKind.SkippedTokens };
            }
        }

        return false;
    }

    private bool MatchAlwaysReturns(SyntaxNode match)
    {
        bool any = false;
        foreach (SyntaxNode arm in MatchArms(match))
        {
            any = true;
            SyntaxNode? body = ArmBody(arm);
            bool returns = body switch
            {
                null => true,
                { Kind: SyntaxKind.Block } => EndsWithReturn(body),
                { Kind: SyntaxKind.ReturnStatement or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens } => true,
                { Kind: SyntaxKind.ExpressionStatement } => TreeReader.FirstExpression(body) is { } inner
                    && ((inner.Kind == SyntaxKind.IfExpression && IfAlwaysReturns(inner))
                        || (inner.Kind == SyntaxKind.MatchExpression && MatchAlwaysReturns(inner))),
                _ => false,
            };
            if (!returns)
            {
                return false;
            }
        }

        return any;
    }

    private AgniType CheckMatch(SyntaxNode match, bool asValue, bool finalLine, AgniType? expected)
    {
        int reportedBefore = _diagnostics.Count;
        bool broken = _broken.Contains(match);
        SyntaxNode? scrutinee = TreeReader.FirstExpression(match);
        AgniType type = scrutinee is null || TreeReader.IsAlreadyReported(scrutinee) ? AgniType.Error : CheckValue(scrutinee);
        FieldSymbol? personal = PersonalPath(scrutinee);
        var rows = new List<(SyntaxNode Arm, Pat Pattern, bool Clean)>();
        var values = new List<(AgniType Type, SyntaxNode? Value)>();
        foreach (SyntaxNode arm in MatchArms(match))
        {
            Scope outer = _scope;
            _scope = new Scope(ScopeKind.Block, outer);
            (Pat pattern, bool clean) = ArmPattern(arm) is { } patternNode ? CheckPattern(patternNode, type) : (Pat.Wild, true);
            if (ArmPattern(arm) is { } bound)
            {
                MarkPersonalPattern(bound, personal);
            }

            SyntaxNode? body = ArmBody(arm);
            if (body is not null && body.Kind != SyntaxKind.Block && ArmIsBroken(match, arm))
            {
                if (asValue)
                {
                    values.Add((AgniType.Error, null));
                }
            }
            else if (body is not null)
            {
                if (asValue)
                {
                    AgniType? hint = expected ?? values.FirstOrDefault(v => !v.Type.IsError && v.Type.Kind != TypeKind.Nothing).Type;
                    if (expected is null)
                    {
                        MarkSoftTail(body, hint);
                    }

                    (AgniType? armType, SyntaxNode? value) = body.Kind == SyntaxKind.Block ? CheckValueBlock(body, hint) : CheckArmValue(body, finalLine, hint);
                    if (armType is not null)
                    {
                        values.Add((armType, value));
                    }
                }
                else if (body.Kind == SyntaxKind.Block)
                {
                    CheckStatements(body);
                }
                else
                {
                    CheckStatement(body);
                }
            }

            _scope = outer;
            rows.Add((arm, pattern, clean && body is not null));
        }

        if (!broken && !type.IsError && rows.All(r => r.Clean) && !IsBrokenData(type))
        {
            CheckCoverage(match, type, rows);
        }

        if (!asValue)
        {
            return AgniType.Nothing;
        }

        if (values.Count == 0 && rows.Count > 0 && !finalLine && !broken && _diagnostics.Count == reportedBefore)
        {
            Report(
                DiagnosticCodes.NoValueToUse,
                match.FirstToken.Span,
                "This 'match' can never give a value: every arm leaves with 'return', 'break' or 'continue'. Write it as a statement on a line of its own.");
            return AgniType.Error;
        }

        AgniType result = values.FirstOrDefault(v => !v.Type.IsError).Type ?? AgniType.Error;
        if (result.IsError)
        {
            return AgniType.Error;
        }

        string giver = "The first arm";
        bool adoptedExpected = false;
        if ((ExpectedCoversAll(expected, values.Select(v => v.Type)) ?? PlainJoin(values.Select(v => v.Type))) is { } joined)
        {
            result = joined;
        }

        if (result == AgniType.IntType
            && expected is { IsError: false, Plain: var expectedPlain } && expectedPlain == AgniType.Byte
            && values.Any(v => v.Type.Plain == AgniType.Byte || (v.Type == AgniType.IntType && v.Value is not null && IsWrittenWholeNumber(v.Value))))
        {
            result = expected;
            adoptedExpected = true;
        }
        else if (result == AgniType.IntType && values.Any(v => v.Type.Plain == AgniType.Byte)
            && values.All(v => v.Type.IsError || v.Type.Plain == AgniType.Byte || (v.Type == AgniType.IntType && v.Value is not null && IsWrittenWholeNumber(v.Value))))
        {
            result = AgniType.Byte;
            giver = "An arm";
        }

        bool armBroken = false;
        foreach ((AgniType armType, SyntaxNode? value) in values)
        {
            if (armType.IsError || RangeFits(result, armType) || WidensTo(result, armType))
            {
                continue;
            }

            string armContext = adoptedExpected
                ? $"{Capitalised(WithShownArticle(result))} is expected here"
                : $"{giver} of this 'match' gives {ShownType(result)}, so every arm must";
            if (result.Plain == AgniType.Byte && armType == AgniType.IntType && value is not null && IsWrittenWholeNumber(value))
            {
                if (!ExpectType(result, armType, value, armContext) || TypeOfRecorded(value)?.Plain != AgniType.Byte)
                {
                    armBroken = true;
                }

                continue;
            }

            if (finalLine)
            {
                return values.Exists(v => v.Type == AgniType.Nothing) ? AgniType.Nothing : AgniType.Error;
            }

            if (!ExpectType(result, armType, value ?? match, armContext))
            {
                armBroken = true;
            }
        }

        return armBroken ? AgniType.Error : result;
    }

    private (AgniType? Type, SyntaxNode? Value) CheckArmValue(SyntaxNode statement, bool finalLine, AgniType? expected)
    {
        if (statement.Kind == SyntaxKind.ExpressionStatement && TreeReader.FirstExpression(statement) is { } value)
        {
            return TreeReader.IsAlreadyReported(value) ? (AgniType.Error, value)
                : finalLine ? (CheckValueOrNothing(value, expected), value)
                : (CheckValue(value, expected), value);
        }

        CheckStatement(statement);
        return statement.Kind is SyntaxKind.ReturnStatement or SyntaxKind.BreakStatement or SyntaxKind.ContinueStatement
            or SyntaxKind.NotYetSupported or SyntaxKind.SkippedTokens
            ? (null, null)
            : (AgniType.Nothing, null);
    }

    private (Pat Pattern, bool Clean) CheckPattern(SyntaxNode node, AgniType type)
    {
        _types[node] = type;
        if (node.Kind == SyntaxKind.Pattern
            && node.Children is [SyntaxNode { Kind: SyntaxKind.SkippedTokens }, SyntaxToken { Kind: TokenKind.TypeName, IsMissing: false } qualifiedCase, ..])
        {
            return CheckCasePattern(node, qualifiedCase, type);
        }

        if (node.Kind != SyntaxKind.Pattern || node.Children[0] is not SyntaxToken first)
        {
            return (Pat.Wild, false);
        }

        if (first.IsMissing)
        {
            return (Pat.Wild, false);
        }

        switch (first.Kind)
        {
            case TokenKind.Underscore:
                return (Pat.Wild, true);
            case TokenKind.Name:
                CheckNameStyle(first, "a name in a pattern", node, node.Span.Start, safeToRename: false);
                var binding = new LocalSymbol(TextOf(first), SymbolKind.LetValue, type, node, first.Span);
                _symbols[node] = binding;
                DeclareLocal(binding);
                return (Pat.Wild, true);
            case TokenKind.IntegerLiteral:
            case TokenKind.Minus:
                SyntaxToken number = node.ChildTokens().Last();
                if (type.Plain == AgniType.Byte)
                {
                    Int128 amount = number.Token.IntegerValue;
                    amount = first.Kind == TokenKind.Minus ? -amount : amount;
                    return number.IsMissing || number.Token.IsMalformed || !CheckByteAmount(node, amount)
                        ? (Pat.Wild, false)
                        : LiteralPattern(node, type, AgniType.Byte, "a Byte", "i:" + amount.ToString(CultureInfo.InvariantCulture));
                }

                long whole = first.Kind == TokenKind.Minus
                    ? unchecked(-(long)number.Token.IntegerValue)
                    : unchecked((long)number.Token.IntegerValue);
                return LiteralPattern(node, type, AgniType.IntType, "a whole number (Int)", "i:" + whole.ToString(CultureInfo.InvariantCulture));
            case TokenKind.TextLiteral:
                return LiteralPattern(node, type, AgniType.Text, "a text", "t:" + (first.Token.TextValue ?? string.Empty));
            case TokenKind.TrueKeyword:
            case TokenKind.FalseKeyword:
                return LiteralPattern(node, type, AgniType.Bool, "true or false (a Bool)", first.Kind == TokenKind.TrueKeyword ? "true" : "false");
            case TokenKind.TypeName:
                return CheckCasePattern(node, first, type);
            default:
                return (Pat.Wild, false);
        }
    }

    private (Pat Pattern, bool Clean) LiteralPattern(SyntaxNode node, AgniType type, AgniType wanted, string what, string key)
    {
        if (type.IsError)
        {
            return (Pat.Wild, false);
        }

        if (type.Plain != wanted)
        {
            Report(
                DiagnosticCodes.TypeMismatch,
                node.Span,
                $"This pattern is {what}, but the value being matched is {type}.");
            return (Pat.Wild, false);
        }

        if (type.Range is { } range)
        {
            object? written = wanted == AgniType.IntType || wanted == AgniType.Byte
                ? long.Parse(key.AsSpan(2), CultureInfo.InvariantCulture)
                : wanted == AgniType.Text ? key[2..] : null;
            if (written is not null)
            {
                _writtenValues[node] = (range, written);
            }
        }

        return (Pat.Of(key), true);
    }

    private (Pat Pattern, bool Clean) CheckCasePattern(SyntaxNode node, SyntaxToken nameToken, AgniType type)
    {
        string name = TextOf(nameToken);
        SyntaxNode? list = node.ChildNode(SyntaxKind.PatternList);
        SyntaxNode[] inner = list is null ? [] : [.. list.ChildNodes().Where(n => n.Kind is SyntaxKind.Pattern or SyntaxKind.SkippedTokens)];
        if (type.IsError)
        {
            CheckPatternsQuietly(inner);
            return (Pat.Wild, false);
        }

        CaseSymbol? made = type.Data?.FindCase(name);
        if (made is null && (IsBrokenData(type) || _clashedTypeNames.Contains(name)))
        {
            CheckPatternsQuietly(inner);
            return (Pat.Wild, false);
        }

        if (made is null)
        {
            if (!_broken.Contains(node))
            {
                ReportUnknownCase(nameToken, name, type);
            }

            CheckPatternsQuietly(inner);
            return (Pat.Wild, false);
        }

        _symbols[node] = made;
        int count = made.Fields.Count;
        bool bracketsWanted = count > 0 || BuiltInTypes.IsOkWithoutValue(made);
        if ((list is not null) != bracketsWanted || inner.Length != count)
        {
            if (!IsBrokenData(type) && !_broken.Contains(node))
            {
                ReportPatternCount(node, nameToken, list, made, inner.Length);
            }

            for (int i = 0; i < inner.Length; i++)
            {
                CheckPattern(inner[i], i < count ? made.Fields[i].Type : AgniType.Error);
            }

            return (Pat.Wild, false);
        }

        var args = new List<Pat>();
        bool clean = true;
        for (int i = 0; i < count; i++)
        {
            (Pat sub, bool subClean) = CheckPattern(inner[i], made.Fields[i].Type);
            MarkPersonalPattern(inner[i], WebLogNames.IsPersonal(made.Fields[i]) ? made.Fields[i] : null);
            args.Add(sub);
            clean &= subClean;
        }

        return (new Pat(made.Name, args), clean);
    }

    private void CheckPatternsQuietly(SyntaxNode[] patterns)
    {
        foreach (SyntaxNode pattern in patterns)
        {
            CheckPattern(pattern, AgniType.Error);
        }
    }

    private void ReportUnknownCase(SyntaxToken nameToken, string name, AgniType type)
    {
        string elsewhere = _cases.TryGetValue(name, out CaseSymbol? other) && other.Owner.Type != type
            ? $" It is a case of '{other.Owner.Name}'."
            : string.Empty;
        if (type.Data is not { } data)
        {
            Report(
                DiagnosticCodes.UnknownCase,
                nameToken.Span,
                $"'{name}' names a case, but the value being matched is {type}, which has no cases.{elsewhere} Match it with a name, '_', or a fixed value instead.");
            return;
        }

        string[] names = [.. data.Cases.Select(c => c.Name)];
        IReadOnlyList<string> closest = NameDistance.Closest(name, names);
        SuggestedFix? fix = closest.Count == 1
            ? new SuggestedFix($"Use '{closest[0]}'", [new TextEdit(Location(nameToken.Span), closest[0])], isMachineSafe: NameDistance.Between(name, closest[0]) <= 1 && elsewhere.Length == 0)
            : null;
        string kind = data.IsChoice ? "choice" : "record";
        Report(
            DiagnosticCodes.UnknownCase,
            nameToken.Span,
            $"'{name}' is not a case of the {kind} '{data.Name}'.{elsewhere} {(data.IsChoice ? "Its cases are " + CaseList(data) : "A record has one case, written by its own name: " + data.Name)}.{(closest.Count == 1 ? $" Did you mean '{closest[0]}'?" : string.Empty)}",
            RelatedTo(data, $"'{data.Name}' is declared here"),
            fix is null ? null : [fix]);
    }

    private void ReportPatternCount(SyntaxNode node, SyntaxToken nameToken, SyntaxNode? list, CaseSymbol made, int given)
    {
        int count = made.Fields.Count;
        string wildcards = string.Join(", ", Enumerable.Repeat("_", count));
        string message;
        SuggestedFix? fix = null;
        if (made.Owner.IsBuiltIn && BuiltInPatternCount(made, list, given, nameToken) is { } builtIn)
        {
            Report(DiagnosticCodes.PatternFieldCount, list?.Span ?? node.Span, builtIn.Message, fixes: builtIn.Fix is null ? null : [builtIn.Fix]);
            return;
        }

        if (count == 0)
        {
            message = $"'{made.Name}' has no fields, so its pattern is written without brackets: {made.Name}.";
            if (list is not null)
            {
                fix = new SuggestedFix("Remove the brackets", [new TextEdit(Location(list.Span), string.Empty)], isMachineSafe: given == 0);
            }
        }
        else if (list is null)
        {
            message = $"'{made.Name}' has {Fields(count)} ({FieldList(made)}), so its pattern gives one pattern for each: {made.Name}({wildcards}) matches any {made.Name}.";
            fix = new SuggestedFix($"Write {made.Name}({wildcards})", [new TextEdit(Location(new TextSpan(nameToken.Span.End, 0)), "(" + wildcards + ")")], isMachineSafe: true);
        }
        else
        {
            message = $"'{made.Name}' has {Fields(count)} ({FieldList(made)}), but this pattern gives {given}. Give one pattern for each field, in order; use '_' for a field you do not need.";
        }

        Report(DiagnosticCodes.PatternFieldCount, list?.Span ?? node.Span, message, RelatedTo(made, $"'{made.Name}' is declared here"), fix is null ? null : [fix]);
    }

    private static string Fields(int count) => count == 1 ? "1 field" : count.ToString(CultureInfo.InvariantCulture) + " fields";

    private void CheckCoverage(SyntaxNode match, AgniType type, List<(SyntaxNode Arm, Pat Pattern, bool Clean)> rows)
    {
        var coverage = new Coverage();
        var earlier = new List<Pat[]>();
        var hidden = new List<SyntaxNode>();
        foreach ((SyntaxNode arm, Pat pattern, _) in rows)
        {
            if (coverage.Missing([type], earlier, [pattern], 1).Count == 0)
            {
                hidden.Add(arm);
            }

            earlier.Add([pattern]);
        }

        List<Pat[]> missing = coverage.Missing([type], earlier, [Pat.Wild], MissingCaseLimit);
        if (coverage.OverBudget)
        {
            Report(
                DiagnosticCodes.MissingCase,
                match.FirstToken.Span,
                "This 'match' has too many arms and fields for the compiler to work out whether every case is handled. Split it into smaller matches, for example one 'match' per field, or add an 'else =>' arm.");
            return;
        }

        foreach (SyntaxNode arm in hidden)
        {
            ReportArmNeverRuns(arm);
        }

        if (missing.Count == 0)
        {
            _exhaustiveMatches.Add(match);
            return;
        }

        SyntaxToken keyword = match.FirstToken;
        bool anyValue = missing.Exists(w => w[0].IsWild);
        string[] described = [.. missing.Select(w => w[0].IsWild ? "else" : Coverage.Describe(type, w[0]))];
        string more = missing.Count >= MissingCaseLimit ? " (and possibly more)" : string.Empty;
        string message = anyValue
            ? $"This 'match' does not handle every {type}: no arm catches the values that its patterns do not name. Add an 'else =>' arm for them."
            : described.Length == 1
                ? $"This 'match' does not handle the case {described[0]}. Add an arm for it, or an 'else =>' arm."
                : $"This 'match' does not handle the cases {JoinNames(described)}{more}. Add an arm for each, or an 'else =>' arm.";
        IReadOnlyList<SuggestedFix>? fixes = MissingArmsFix(match, anyValue ? ["else"] : described) is { } fix ? [fix] : null;
        Report(DiagnosticCodes.MissingCase, keyword.Span, message, null, fixes);
    }

    private void ReportArmNeverRuns(SyntaxNode arm)
    {
        SyntaxElement head = arm.Children[0];
        TextSpan line = TextSpan.FromBounds(LineStart(arm.Span.Start), LineEndWithBreak(arm.Span.End));
        Report(
            DiagnosticCodes.ArmNeverRuns,
            head.Span,
            "This arm can never run: every value it matches is already handled by an arm above it. Remove it, or move it above the arm that hides it.",
            fixes: [new SuggestedFix("Remove this arm", [new TextEdit(Location(line), string.Empty)], isMachineSafe: false)]);
    }

    private SuggestedFix? MissingArmsFix(SyntaxNode match, string[] arms)
    {
        SyntaxNode? body = match.ChildNode(SyntaxKind.MatchBody);
        if (body?.LastToken is not { IsMissing: false, Kind: TokenKind.CloseBrace } close)
        {
            return null;
        }

        string text = _file.Text;
        int closeLine = LineStart(close.Span.Start);
        string closeIndent = Indentation(closeLine);
        SyntaxNode? firstArm = MatchArms(match).FirstOrDefault();
        string armIndent = firstArm is not null && LineStart(firstArm.Span.Start) is int armLine
            && text.AsSpan(armLine, firstArm.Span.Start - armLine).IsWhiteSpace()
            ? text[armLine..firstArm.Span.Start]
            : closeIndent + "    ";
        string lines = string.Concat(arms.Select(a => armIndent + a + " => {}\n"));
        bool braceStartsLine = text.AsSpan(closeLine, close.Span.Start - closeLine).IsWhiteSpace();
        TextEdit edit = braceStartsLine
            ? new TextEdit(Location(new TextSpan(closeLine, 0)), lines)
            : new TextEdit(Location(new TextSpan(close.Span.Start, 0)), "\n" + lines + closeIndent);
        return new SuggestedFix(arms.Length == 1 ? "Add an arm for the missing case" : "Add an arm for each missing case", [edit], isMachineSafe: false);
    }

    private int LineStart(int position)
    {
        string text = _file.Text;
        int start = Math.Min(position, text.Length);
        while (start > 0 && text[start - 1] != '\n')
        {
            start--;
        }

        return start;
    }

    private int LineEndWithBreak(int position)
    {
        string text = _file.Text;
        int end = text.IndexOf('\n', Math.Min(position, text.Length));
        return end < 0 ? text.Length : end + 1;
    }

    private string Indentation(int lineStart)
    {
        string text = _file.Text;
        int end = lineStart;
        while (end < text.Length && text[end] is ' ' or '\t')
        {
            end++;
        }

        return text[lineStart..end];
    }
}
