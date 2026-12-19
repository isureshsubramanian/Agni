using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private static readonly string[] RangeBases = ["Int", "Float", "Text", "Byte"];

    private readonly Dictionary<string, RangeTypeSymbol> _rangeTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<SyntaxNode, RangeTypeSymbol> _rangeChecks = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, RangeTypeSymbol> _rangeConversions = new(ReferenceEqualityComparer.Instance);
    private RangeTypeSymbol? _rule;

    private void DeclareRangeTypes()
    {
        foreach (SyntaxNode item in _tree.Root.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeDeclaration))
        {
            DeclareRangeType(item);
        }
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
            ReportNotYetSupported(item.Span, "A 'type' line without a 'where' rule (another name for an existing type) is");
            _unsupportedTypeNames.Add(name);
            return;
        }

        AgniType? baseType = RangeBase(baseNode);
        if (baseType is null || view.Rule is not { } rule)
        {
            _unsupportedTypeNames.Add(name);
            return;
        }

        if (!ClaimTypeName(name, nameToken.Span))
        {
            return;
        }

        AgniType type = AgniType.ForRange(name, baseType);
        var symbol = new RangeTypeSymbol(name, type, view.IsPublic, item, nameToken.Span, rule, Formatter.OneLine(_tree, rule));
        type.Attach(symbol);
        _symbols[item] = symbol;
        _rangeTypes[name] = symbol;
    }

    private AgniType? RangeBase(SyntaxNode baseNode)
    {
        var written = new TypeSyntax(baseNode);
        if (written.Name.IsMissing)
        {
            return null;
        }

        string name = TextOf(written.Name);
        if (!written.MayBeAbsent && !written.Arguments.Any() && RangeBases.Contains(name))
        {
            return AgniType.FromName(name);
        }

        bool known = AgniType.FromName(name) is not null
            || LaterFeatureTypes.Contains(name)
            || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal)
            || DeclaredTypeNames().Contains(name);
        if (known)
        {
            ReportNotYetSupported(baseNode.Span, $"A range type over {_tree.TextOf(baseNode)} (so far a rule can be given to Int, Float, Text and Byte) is");
            return null;
        }

        ResolveType(baseNode);
        return null;
    }

    private HashSet<string> DeclaredTypeNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (SyntaxNode item in _tree.Root.ChildNodes())
        {
            SyntaxToken? token = item.Kind switch
            {
                SyntaxKind.TypeDeclaration => new RangeTypeSyntax(item).Name,
                SyntaxKind.RecordDeclaration or SyntaxKind.ChoiceDeclaration => TreeReader.NameToken(item),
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
        foreach (RangeTypeSymbol range in _rangeTypes.Values)
        {
            _body = new BodyContext(range.Name, AgniType.Bool, IsTest: false, range.Declaration!, null);
            _scope = new Scope(ScopeKind.Function, _fileScope);
            _rule = range;
            _promise = new PromiseContext(false, range.Name, AgniType.Bool);
            try
            {
                CheckCondition(range.Rule, "where");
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

        if (!ExpectType(expected.Base!, actual.Plain, value, context))
        {
            return false;
        }

        if (FromOutside(value) is { } foreign)
        {
            ReportUncheckedConversion(expected.Range!, value, foreign);
            return false;
        }

        _rangeChecks[value] = expected.Range!;
        return true;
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
            [Related(range.NameSpan, $"the rule of {range.Name} is here")]);

    private bool ReportMutRangeArgument(SyntaxNode argument, AgniType type, ParameterSymbol parameter, FunctionSymbol function, SyntaxNode value)
    {
        if (parameter.Marker != ParameterMarker.Mut || type.IsError || parameter.Type.IsError || type == parameter.Type
            || (type.Kind != TypeKind.Range && parameter.Type.Kind != TypeKind.Range)
            || new ArgumentSyntax(argument).Marker is not { IsMissing: false })
        {
            return false;
        }

        Report(
            DiagnosticCodes.TypeMismatch,
            value.Span,
            $"Parameter '{parameter.Name}' of '{function.Name}' is {parameter.Type} and is changed in place with 'mut', so the value given must already be {WithArticle(parameter.Type)}; this is {type}. "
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

        string name = TextOf(nameToken);
        if (!string.Equals(name, RangeTypeSymbol.ConversionName, StringComparison.Ordinal))
        {
            Report(
                DiagnosticCodes.RangeTypeFunctionUnknown,
                nameToken.Span,
                $"The range type '{range.Name}' has one function of its own, the checked conversion '{range.Name}.{RangeTypeSymbol.ConversionName}(...)'; it has no '{name}'.",
                fixes: [new SuggestedFix($"Use '{RangeTypeSymbol.ConversionName}'", [new TextEdit(Location(nameToken.Span), RangeTypeSymbol.ConversionName)], isMachineSafe: false)]);
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (arguments.Length != 1)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                call.ChildNode(SyntaxKind.ArgumentList)?.Span ?? call.Span,
                $"'{range.Name}.{RangeTypeSymbol.ConversionName}' takes 1 argument, the {range.Base} to check, but this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        if (TreeReader.FirstExpression(arguments[0]) is not { } value)
        {
            return AgniType.Error;
        }

        AgniType given = CheckValue(value, range.Base);
        if (!ExpectType(range.Base, given.Plain, value, $"'{range.Name}.{RangeTypeSymbol.ConversionName}' checks {WithArticle(range.Base)}"))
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
            [Related(range.NameSpan, $"{name} is declared here")]);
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
