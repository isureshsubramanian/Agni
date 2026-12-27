using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly string[] RangeBases = ["Int", "Float", "Text", "Byte"];

    private readonly Dictionary<string, RangeTypeSymbol> _rangeTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, RangeTypeSymbol> _rangeChecks = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, RangeTypeSymbol> _rangeConversions = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, RangeTypeSymbol> _rangeCheckedAbove = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, (RangeTypeSymbol Target, object Written)> _writtenValues = new(ReferenceEqualityComparer.Instance);
    private RangeTypeSymbol? _rule;

    private void DeclareRangeTypes()
    {
        List<SyntaxNode> pending = [.. _tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeDeclaration)];
        bool progress = true;
        while (pending.Count > 0 && progress)
        {
            progress = false;
            foreach (SyntaxNode item in pending.ToArray())
            {
                if (WaitsForRangeType(item, pending))
                {
                    continue;
                }

                pending.Remove(item);
                DeclareRangeType(item);
                progress = true;
            }
        }

        ReportCircles(pending);
    }

    private void ReportCircles(List<SyntaxNode> pending)
    {
        var byName = new Dictionary<string, SyntaxNode>(StringComparer.Ordinal);
        foreach (SyntaxNode item in pending)
        {
            if (new RangeTypeSyntax(item).Name is { IsMissing: false } name)
            {
                byName[TextOf(name)] = item;
                _unsupportedTypeNames.Add(TextOf(name));
            }
        }

        var reported = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode item in pending)
        {
            var path = new List<string>();
            SyntaxNode? current = item;
            while (current is not null && new RangeTypeSyntax(current).Name is { IsMissing: false } token && !path.Contains(TextOf(token)))
            {
                path.Add(TextOf(token));
                current = new RangeTypeSyntax(current).Base is { } baseNode && new TypeSyntax(baseNode) is { Name.IsMissing: false } written
                    && byName.TryGetValue(TextOf(written.Name), out SyntaxNode? next) ? next : null;
            }

            if (current is null || new RangeTypeSyntax(current).Name is not { IsMissing: false } start)
            {
                continue;
            }

            int at = path.IndexOf(TextOf(start));
            string[] circle = [.. path.Skip(at)];
            if (!reported.Add(string.Join(">", circle.Order(StringComparer.Ordinal))))
            {
                continue;
            }

            SyntaxNode first = byName[circle[0]];
            Report(
                DiagnosticCodes.RangeTypesDependOnEachOther,
                new RangeTypeSyntax(first).Name!.Span,
                $"The range types {string.Join(" -> ", circle.Append(circle[0]))} are defined over each other in a circle, so none of them ends in a plain type. Base one of them on Int, Float, Text or Byte.");
        }
    }

    private bool WaitsForRangeType(SyntaxNode item, List<SyntaxNode> pending)
    {
        if (new RangeTypeSyntax(item).Base is not { } baseNode || new TypeSyntax(baseNode) is { Name.IsMissing: true })
        {
            return false;
        }

        string baseName = TextOf(new TypeSyntax(baseNode).Name);
        if (RangeBases.Contains(baseName))
        {
            return false;
        }

        foreach (SyntaxNode other in pending)
        {
            var view = new RangeTypeSyntax(other);
            if (view.Where is not null && view.Name is { IsMissing: false } name && string.Equals(TextOf(name), baseName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void DeclareRangeType(SyntaxNode item)
    {
        var view = new RangeTypeSyntax(item);
        if (view.Name is not { IsMissing: false } nameToken)
        {
            return;
        }

        string name = TextOf(nameToken);
        if (nameToken.Kind == TokenKind.Name)
        {
            ReportTypeNameStyle(nameToken, "a type");
        }

        if (view.Base is not { } baseNode || _broken.Contains(baseNode) || item.ChildToken(TokenKind.Equal) is not { IsMissing: false })
        {
            _unsupportedTypeNames.Add(name);
            return;
        }

        if (view.Where is null)
        {
            Report(
                DiagnosticCodes.RangeTypeWithoutRule,
                nameToken.Span,
                $"The type '{name}' has no 'where' rule, so it would only be another name for {_tree.TextOf(baseNode)}, which adds no safety. "
                + $"Give it a rule, as in 'type {name} = {_tree.TextOf(baseNode)} where value >= 0', or use {_tree.TextOf(baseNode)} itself.");
            _unsupportedTypeNames.Add(name);
            return;
        }

        (AgniType? baseType, RangeTypeSymbol? parent) = RangeBase(baseNode);
        if (baseType is null || view.Rule is not { } rule)
        {
            _unsupportedTypeNames.Add(name);
            return;
        }

        if (view.IsPublic && parent is { IsPublic: false })
        {
            ReportPrivateSymbol(baseNode, parent, "a public range type's base");
        }

        if (!ClaimTypeName(name, nameToken.Span))
        {
            return;
        }

        AgniType type = AgniType.ForRange(name, baseType);
        var symbol = new RangeTypeSymbol(name, type, view.IsPublic, item, nameToken.Span, rule, Formatter.OneLine(_tree, rule), parent);
        type.Attach(symbol);
        _symbols[item] = symbol;
        _rangeTypes[name] = symbol;
    }

    private (AgniType? Plain, RangeTypeSymbol? Parent) RangeBase(SyntaxNode baseNode)
    {
        var written = new TypeSyntax(baseNode);
        if (written.Name.IsMissing)
        {
            return (null, null);
        }

        if (baseNode.ChildToken(TokenKind.Dot) is not null)
        {
            AgniType imported = ResolveType(baseNode);
            if (imported.Range is { } importedRange)
            {
                return (importedRange.Base, importedRange);
            }

            if (!imported.IsError)
            {
                ReportNotYetSupported(baseNode.Span, $"A range type over {_tree.TextOf(baseNode)} is");
            }

            return (null, null);
        }

        string name = TextOf(written.Name);
        bool plainName = !written.MayBeAbsent && !written.Arguments.Any();
        if (plainName && RangeBases.Contains(name))
        {
            return (AgniType.FromName(name), null);
        }

        if (plainName && _rangeTypes.TryGetValue(name, out RangeTypeSymbol? parent))
        {
            return (parent.Base, parent);
        }

        if (_unsupportedTypeNames.Contains(name))
        {
            return (null, null);
        }

        if (_foreignObjectNames.ContainsKey(name))
        {
            Report(DiagnosticCodes.ForeignObjectInTypeRule, baseNode.Span, "An opaque .NET object cannot have a type rule.");
            return (null, null);
        }

        bool known = AgniType.FromName(name) is not null
            || LaterFeatureTypes.Contains(name)
            || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal) || IsReservedDatabaseTypeName(name) || IsJsonTypeName(name)
            || DeclaredTypeNames().Contains(name);
        if (known)
        {
            ReportNotYetSupported(baseNode.Span, $"A range type over {_tree.TextOf(baseNode)} (so far a rule can be given to Int, Float, Text, Byte and another range type) is");
            return (null, null);
        }

        ResolveType(baseNode);
        return (null, null);
    }

    private HashSet<string> DeclaredTypeNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            SyntaxToken? token = item.Kind switch
            {
                SyntaxKind.TypeDeclaration => new RangeTypeSyntax(item).Name,
                SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration or SyntaxKind.KeeperDeclaration or SyntaxKind.InterfaceDeclaration => TreeReader.NameToken(item),
                _ => null,
            };
            if (token is { IsMissing: false })
            {
                names.Add(TextOf(token));
            }
        }

        return names;
    }

    private void CheckRangeRules()
    {
        var usable = new HashSet<RangeTypeSymbol>(ReferenceEqualityComparer.Instance);
        foreach (RangeTypeSymbol range in _rangeTypes.Values)
        {
            int errorsBefore = _diagnostics.Count(d => d.Severity == Severity.Error);
            _body = new BodyContext(range.Name, AgniType.Bool, IsTest: false, range.Declaration!, null);
            _scope = new Scope(ScopeKind.Function, _fileScope);
            _rule = range;
            _promise = new PromiseContext(false, range.Name, AgniType.Bool);
            try
            {
                CheckCondition(range.Rule, "where");
                CheckForeignObjectRule(range.Rule, DiagnosticCodes.ForeignObjectInTypeRule);
                if (_diagnostics.Count(d => d.Severity == Severity.Error) == errorsBefore
                    && _types.TryGetValue(range.Rule, out AgniType? ruleType) && ruleType == AgniType.Bool)
                {
                    CheckRuleStopsOnce(range);
                    if (_diagnostics.Count(d => d.Severity == Severity.Error) == errorsBefore)
                    {
                        usable.Add(range);
                    }
                }
            }
            finally
            {
                _rule = null;
                _promise = null;
                _insideOld = false;
                _scope = _fileScope;
                _body = null;
            }
        }

        CheckRulesThatNeverHold(usable);
    }

    private AgniType? CheckRuleValue(SyntaxNode expression)
    {
        if (_rule is not { } rule)
        {
            return null;
        }

        _symbols[expression] = rule.Value;
        return rule.Base;
    }

    private bool ExpectRange(AgniType expected, AgniType actual, SyntaxNode value, string context)
    {
        if (expected.Kind != TypeKind.Range)
        {
            return ExpectType(expected, actual.Plain, value, context);
        }

        RangeTypeSymbol target = expected.Range!;
        if (actual.Kind == TypeKind.Range && actual.Range!.Descends(target))
        {
            return true;
        }

        if (!ExpectType(expected.Base!, actual.Plain, value, context))
        {
            return false;
        }

        if (FromOutside(value) is { } foreign)
        {
            ReportUncheckedConversion(target, value, foreign);
            return false;
        }

        _rangeChecks[value] = target;
        if (actual.Kind == TypeKind.Range && target.Descends(actual.Range!))
        {
            _rangeCheckedAbove[value] = actual.Range!;
        }
        else if (actual.Kind != TypeKind.Range)
        {
            CheckWrittenRangeValues(value, target);
        }

        return true;
    }

    private void CheckWrittenRangeValues(SyntaxNode value, RangeTypeSymbol target)
    {
        if (RuleEvaluator.WrittenValue(value) is { } written)
        {
            _writtenValues[value] = (target, written);
            return;
        }

        SyntaxNode expression = TreeReader.Unwrap(value);
        IEnumerable<SyntaxNode?> branches = expression.Kind switch
        {
            SyntaxKind.IfExpression => BranchBlocks(expression),
            SyntaxKind.MatchExpression => MatchArms(expression).Select(ArmBody),
            SyntaxKind.WithExpression or SyntaxKind.WithStatement => [TreeReader.Block(expression)],
            _ => [],
        };
        foreach (SyntaxNode? branch in branches)
        {
            SyntaxNode? tail = branch?.Kind == SyntaxKind.Block ? TreeReader.Statements(branch).LastOrDefault() : branch;
            SyntaxNode? result = tail?.Kind switch
            {
                SyntaxKind.ExpressionStatement => TreeReader.FirstExpression(tail),
                SyntaxKind.WithStatement => tail,
                _ => null,
            };
            if (result is not null && TypeOfRecorded(result)?.Kind != TypeKind.Range)
            {
                CheckWrittenRangeValues(result, target);
            }
        }
    }

    private void ResolveWrittenValues()
    {
        var evaluator = new RuleEvaluator(_symbols, _types);
        foreach ((SyntaxNode node, (RangeTypeSymbol target, object written)) in _writtenValues)
        {
            if (target.Base == AgniType.Byte && written is long number && (number < 0 || number > 255))
            {
                continue;
            }

            bool undecided = false;
            foreach (RangeTypeSymbol range in target.Chain)
            {
                bool? holds = _fileScope.Modules?.FileOf(range) is { } imported
                    ? imported.EvaluateRule(range, written)
                    : evaluator.Holds(range.Rule, range.Value, written);
                if (holds == false)
                {
                    Report(
                        DiagnosticCodes.WrittenValueBreaksRule,
                        node.Span,
                        $"The value {ShownValue(written)} does not fit {range.Name} where {range.RuleText}. "
                        + (node.Kind == SyntaxKind.Pattern
                            ? "This case can never match and can be removed."
                            : $"Write a value that keeps the rule, or use '{range.Name}.{RangeTypeSymbol.ConversionName}(...)', which gives a Result."),
                        [Related(range, $"the rule of {range.Name} is here")]);
                    _rangeChecks.Remove(node);
                    undecided = false;
                    break;
                }

                undecided |= holds is null;
            }

            if (!undecided)
            {
                _rangeChecks.Remove(node);
            }

            KeepWrittenValue(node, !undecided);
        }
    }

    private static string ShownValue(object written) => written switch
    {
        string text => Agni.Runtime.DataText.Quote(text),
        double fraction => Agni.Runtime.AgniText.OfFloat(fraction),
        long whole => whole.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => written.ToString() ?? string.Empty,
    };

    private void CheckRangeLoops()
    {
        var edges = new Dictionary<object, List<object>>(ReferenceEqualityComparer.Instance);
        List<object> EdgesOf(object key)
        {
            if (edges.TryGetValue(key, out List<object>? known))
            {
                return known;
            }

            var found = new List<object>();
            edges[key] = found;
            SyntaxNode? root = key is RangeTypeSymbol range ? range.Rule : (key as FunctionSymbol)?.Declaration;
            if (root is null)
            {
                return found;
            }

            foreach (SyntaxNode node in root.DescendantNodesAndSelf())
            {
                if (_rangeChecks.TryGetValue(node, out RangeTypeSymbol? checkedType))
                {
                    found.AddRange(checkedType.Chain);
                }

                if (_rangeConversions.TryGetValue(node, out RangeTypeSymbol? converted))
                {
                    found.AddRange(converted.Chain);
                }

                if (_symbols.TryGetValue(node, out Symbol? symbol) && symbol is FunctionSymbol { IsBuiltIn: false, Declaration: not null } function)
                {
                    found.Add(function);
                }
            }

            return found;
        }

        foreach (RangeTypeSymbol start in _rangeTypes.Values.OrderBy(r => r.Declaration!.Span.Start))
        {
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            List<object>? path = FindWayBack(start, start, [start], seen, EdgesOf);
            if (path is null)
            {
                continue;
            }

            Report(
                DiagnosticCodes.RangeRuleLoops,
                start.NameSpan,
                $"Checking a {start.Name} runs its rule, and the rule ends up giving a value to a {start.Name}, which runs the rule again, forever: "
                + string.Join(" -> ", path.Select(NameOfNode)) + ". "
                + "Write the rule with plain comparisons, or have the function it calls take the plain type.",
                [Related(start.Rule.Span, "the rule is here")]);
        }
    }

    private static string NameOfNode(object node) => node switch
    {
        RangeTypeSymbol range => range.Name,
        FunctionSymbol function => "'" + function.Name + "'",
        _ => string.Empty,
    };

    private static List<object>? FindWayBack(object current, RangeTypeSymbol goal, List<object> path, HashSet<object> seen, Func<object, List<object>> edgesOf)
    {
        foreach (object next in edgesOf(current))
        {
            if (ReferenceEquals(next, goal))
            {
                return [.. path, next];
            }

            if (!seen.Add(next))
            {
                continue;
            }

            path.Add(next);
            List<object>? found = FindWayBack(next, goal, path, seen, edgesOf);
            if (found is not null)
            {
                return found;
            }

            path.RemoveAt(path.Count - 1);
        }

        return null;
    }

    private FunctionSymbol? FromOutside(SyntaxNode value)
    {
        SyntaxNode current = TreeReader.Unwrap(value);
        while (true)
        {
            switch (current.Kind)
            {
                case SyntaxKind.UnaryExpression when current.ChildTokens().FirstOrDefault()?.Kind == TokenKind.AwaitKeyword:
                case SyntaxKind.TryExpression:
                    if (TreeReader.FirstExpression(current) is not { } inner)
                    {
                        return null;
                    }

                    current = TreeReader.Unwrap(inner);
                    continue;
                case SyntaxKind.CallExpression when _symbols.TryGetValue(current, out Symbol? called) && called is FunctionSymbol function:
                    if (function.Foreign is not null)
                    {
                        return function;
                    }

                    if (function == BuiltIns.Unwrap && current.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.FieldAccessExpression } access
                        && TreeReader.FirstExpression(access) is { } receiver)
                    {
                        current = TreeReader.Unwrap(receiver);
                        continue;
                    }

                    return null;
                default:
                    return null;
            }
        }
    }

    private void ReportUncheckedConversion(RangeTypeSymbol range, SyntaxNode value, FunctionSymbol foreign) =>
        Report(
            DiagnosticCodes.UncheckedConversion,
            value.Span,
            $"This value comes straight from the .NET method '{foreign.Name}', so it cannot become {WithArticle(range.Type)} without a check. "
            + $"Convert it with '{range.Name}.{RangeTypeSymbol.ConversionName}(...)', which gives a Result, and handle the case where it does not keep the rule '{range.RuleText}'.",
            [Related(range, $"the rule of {range.Name} is here")]);

    private bool ReportMutRangeArgument(SyntaxNode argument, AgniType type, ParameterSymbol parameter, FunctionSymbol function, SyntaxNode value, AgniType? wanted = null)
    {
        AgniType expected = wanted ?? parameter.Type;
        if (parameter.Marker != ParameterMarker.Mut || type.IsError || expected.IsError || type == expected
            || (type.Kind != TypeKind.Range && expected.Kind != TypeKind.Range)
            || new ArgumentSyntax(argument).Marker is not { IsMissing: false })
        {
            return false;
        }

        Report(
            DiagnosticCodes.TypeMismatch,
            value.Span,
            $"Parameter '{parameter.Name}' of '{function.Name}' is {expected} and is changed in place with 'mut', so the value given must already be {WithArticle(expected)}; this is {type}. "
            + "A rule is checked when a value is handed over, which cannot happen for a value that is changed in place.");
        return true;
    }

    private AgniType? CheckRangeCall(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, SyntaxToken nameToken)
    {
        SyntaxNode? receiver = TreeReader.FirstExpression(callee);
        if (receiver is null || TreeReader.Unwrap(receiver) is not { Kind: SyntaxKind.NameExpression } named
            || named.ChildTokens().FirstOrDefault() is not { Kind: TokenKind.TypeName } typeToken
            || _scope.Lookup(TextOf(typeToken)) is not null)
        {
            return null;
        }

        string typeName = TextOf(typeToken);
        if (_unsupportedTypeNames.Contains(typeName) || _clashedTypeNames.Contains(typeName))
        {
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (!_rangeTypes.TryGetValue(typeName, out RangeTypeSymbol? range))
        {
            return null;
        }

        return CheckRangeConversion(call, arguments, nameToken, range, range.Name);
    }

    private AgniType CheckRangeConversion(SyntaxNode call, SyntaxNode[] arguments, SyntaxToken nameToken, RangeTypeSymbol range, string typeName)
    {
        string name = TextOf(nameToken);
        if (!string.Equals(name, RangeTypeSymbol.ConversionName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.RangeTypeFunctionUnknown,
                nameToken.Span,
                $"The range type '{typeName}' has one function of its own, the checked conversion '{typeName}.{RangeTypeSymbol.ConversionName}(...)'; it has no '{name}'.",
                fixes: [new SuggestedFix($"Use '{RangeTypeSymbol.ConversionName}'", [new TextEdit(Location(nameToken.Span), RangeTypeSymbol.ConversionName)], isMachineSafe: false)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (arguments.Length != 1)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'{typeName}.{RangeTypeSymbol.ConversionName}' takes 1 argument, the {range.Base} to check, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (TreeReader.FirstExpression(arguments[0]) is not { } value)
        {
            return AgniType.Error;
        }

        AgniType given = CheckValue(value, range.Base);
        if (!ExpectType(range.Base, given.Plain, value, $"'{typeName}.{RangeTypeSymbol.ConversionName}' checks {WithArticle(range.Base)}"))
        {
            return AgniType.Error;
        }

        _rangeConversions[call] = range;
        return BuiltInTypes.ResultOf(range.Type, AgniType.Text);
    }

    private bool ReportRangeTypeCalled(SyntaxToken token, SyntaxNode[] arguments)
    {
        string name = TextOf(token);
        if (_unsupportedTypeNames.Contains(name) && FindMaker(name) is null)
        {
            CheckArgumentsQuietly(arguments);
            return true;
        }

        if (!_rangeTypes.TryGetValue(name, out RangeTypeSymbol? range))
        {
            return false;
        }

        Report(
            DiagnosticCodes.RangeTypeCalled,
            token.Span,
            $"'{name}' is a range type, not a record, so '{name}(...)' does not make one. Give the plain {range.Base} where {WithArticle(range.Type)} is wanted (its rule is checked there), "
            + $"or use '{name}.{RangeTypeSymbol.ConversionName}(...)', which gives a Result.",
            [Related(range, $"{name} is declared here")]);
        CheckArgumentsQuietly(arguments);
        return true;
    }

    private bool ReportForeignRangeResult(AgniType declared, SyntaxNode? typeNode)
    {
        AgniType? inner = declared.Kind == TypeKind.Range ? declared : null;
        if (inner is null || typeNode is null)
        {
            return false;
        }

        Report(
            DiagnosticCodes.ForeignGivesRangeType,
            typeNode.Span,
            $"A .NET method cannot promise to keep the rule of {inner.Name}. Bind it as giving back {inner.Base} and convert the result with '{inner.Name}.{RangeTypeSymbol.ConversionName}(...)' where it enters the program.",
            [Related(inner.Range!.NameSpan, $"{inner.Name} is declared here")]);
        return true;
    }
}
