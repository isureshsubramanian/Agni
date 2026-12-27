using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Stack<InlineFunction> _inlineFunctions = new();
    private readonly Dictionary<SyntaxNode, IReadOnlyList<Symbol>> _captures = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<SyntaxNode> _snapshotLoops = new(ReferenceEqualityComparer.Instance);

    private AgniType ResolveFunctionType(SyntaxNode typeReference)
    {
        SyntaxNode? parameterList = typeReference.ChildNode(SyntaxKind.FunctionTypeParameters);
        var parameters = new List<AgniType>();
        bool broken = parameterList is null;
        foreach (SyntaxNode parameter in parameterList?.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeReference) ?? [])
        {
            if (parameter.FirstToken.Kind is TokenKind.MutKeyword or TokenKind.OwnedKeyword)
            {
                ReportNotYetSupported(parameter.FirstToken.Span, $"A '{TextOf(parameter.FirstToken)}' parameter in a function type (whether a function value may change or take its arguments is not decided yet) is");
                broken = true;
                continue;
            }

            AgniType type = ResolveType(parameter);
            if (type.Kind == TypeKind.Nothing)
            {
                ReportNothingAsValueType(parameter, "A parameter of a function type");
                type = AgniType.Error;
            }

            broken |= type.IsError;
            parameters.Add(type);
        }

        AgniType result = AgniType.Nothing;
        if (typeReference.ChildNode(SyntaxKind.ReturnType) is { } returnType && returnType.ChildNode(SyntaxKind.TypeReference) is { } written)
        {
            result = ResolveType(written);
            if (result.Kind == TypeKind.Nothing && !_broken.Contains(returnType))
            {
                ReportNothingWritten(returnType, parameterList);
                result = AgniType.Error;
            }
        }

        return broken || result.IsError ? AgniType.Error : CollectionTypes.FunctionOf(parameters, result);
    }

    private AgniType ResolveSetType(SyntaxNode typeReference, SyntaxNode[] arguments)
    {
        AgniType[] resolved = [.. arguments.Select(ResolveValueTypeArgument)];
        if (resolved.Length != 1)
        {
            string written = resolved.Length == 0 ? "no types" : $"{resolved.Length} types";
            ReportTypeArgumentsShape(typeReference, $"A set is written with the type of its items in < >, as in 'Set<Int>'; here it has {written}.");
            return AgniType.Error;
        }

        if (resolved[0].IsError)
        {
            return AgniType.Error;
        }

        return CheckSetItemType(resolved[0], arguments[0].Span) ? CollectionTypes.SetOf(resolved[0]) : AgniType.Error;
    }

    private bool CheckSetItemType(AgniType item, TextSpan at)
    {
        if (CollectionTypes.IsKeyType(item))
        {
            return true;
        }

        ReportNotYetSupported(at, $"A set of {item} (the items of a set may be Int, Text, Byte, Bool or range types based on those types; which other types may be in a set is not decided yet) is");
        return false;
    }

    private AgniType CheckSetMaking(SyntaxNode call, SyntaxNode callee, SyntaxNode[] arguments, SyntaxNode? argumentList, AgniType? expected)
    {
        _symbols[call] = CollectionTypes.SetMaker;
        _symbols[callee] = CollectionTypes.SetMaker;
        if (arguments.Length != 1)
        {
            Report(
                DiagnosticCodes.WrongArgumentCount,
                (argumentList ?? call).Span,
                $"'Set' takes 1 argument, the list of items, as in 'Set([1, 2, 3])'; this call gives {arguments.Length}.");
            CheckArgumentsQuietly(arguments);
            return AgniType.Error;
        }

        var argument = new ArgumentSyntax(arguments[0]);
        SyntaxNode? value = TreeReader.FirstExpression(arguments[0]);
        if (value is null)
        {
            return AgniType.Error;
        }

        AgniType? hint = expected is { Kind: TypeKind.Set } set ? CollectionTypes.ListOf(set.Element!) : null;
        AgniType type = CheckValue(value, hint);
        if (argument.Marker is { IsMissing: false } marker)
        {
            Report(
                DiagnosticCodes.MarkerDoesNotMatch,
                marker.Span,
                $"'Set' only reads its list, so the call does not say '{TextOf(marker)}'.",
                fixes: [new SuggestedFix($"Remove '{TextOf(marker)}'", [new TextEdit(Location(TextSpan.FromBounds(marker.Span.Start, value.Span.Start)), string.Empty)], isMachineSafe: true)]);
            return AgniType.Error;
        }

        if (type.IsError || ReportUnhandledOperand(value, type, "'Set'"))
        {
            return AgniType.Error;
        }

        if (type.Kind != TypeKind.List)
        {
            Report(DiagnosticCodes.TypeMismatch, value.Span, $"'Set' makes a set from a list, as in 'Set([1, 2, 3])'; this is {WithArticle(type)}.");
            return AgniType.Error;
        }

        return CheckSetItemType(type.Element!, value.Span) ? CollectionTypes.SetOf(type.Element!) : AgniType.Error;
    }

    private AgniType CheckFunctionAsValue(SyntaxNode expression, SyntaxToken token, FunctionSymbol function, AgniType? expected)
    {
        string name = function.Name;
        string? undecided = function.IsBuiltIn ? $"Using the built-in function '{name}' as a value is"
            : function.Foreign is not null ? $"Using the .NET binding '{name}' as a value (passing .NET methods around is not decided yet) is"
            : function.IsAsync ? $"Using the async function '{name}' as a value (function values that wait are not decided yet) is"
            : IsMemberFunction(function) ? $"Using the record function '{name}' as a value is"
            : function.Parameters.Any(p => p.Marker != ParameterMarker.None) ? $"Using '{name}', which has a 'mut' or 'owned' parameter, as a value (function types with 'mut' or 'owned' parameters are not decided yet) is"
            : HasRequires(function) ? $"Using '{name}', which has a 'requires' promise, as a value (where its promise would be checked for a call through a function value is not decided yet) is"
            : null;
        if (undecided is not null && !ProofCode.IsLemma(function))
        {
            ReportNotYetSupported(token.Span, undecided);
            return AgniType.Error;
        }

        AgniType own = CollectionTypes.FunctionOf([.. function.Parameters.Select(p => p.Type)], function.ReturnType);
        if (own.IsError || !function.IsGeneric)
        {
            return own;
        }

        var bindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        if (expected is { Kind: TypeKind.Function })
        {
            Unify(own, expected, bindings, function.TypeParameters);
        }

        AgniType? missing = function.TypeParameters.FirstOrDefault(t => !bindings.ContainsKey(t));
        if (missing is not null)
        {
            Report(
                DiagnosticCodes.FunctionValueTypeNotKnown,
                token.Span,
                $"Agni cannot tell what '{missing.Name}' is when the generic function '{name}' is used as a value here. Use it where a function type is written, such as an argument for a parameter of type '{expected?.Name ?? "fn(...) -> ..."}', or write an inline function that calls it.",
                [Related(function, "the function is declared here")]);
            return AgniType.Error;
        }

        foreach (AgniType parameter in function.TypeParameters)
        {
            if (!CheckLimitArgument(parameter, bindings[parameter], token.Span, function))
            {
                return AgniType.Error;
            }
        }

        _typeArguments[expression] = [.. function.TypeParameters.Select(t => bindings[t])];
        RecordGenericUse(function, token.Span, function.TypeParameters, _typeArguments[expression]);
        return Substitute(own, bindings, function.TypeParameters, out _) ?? AgniType.Error;
    }

    private bool IsMemberFunction(FunctionSymbol function) =>
        _dataTypes.Values.SelectMany(d => d.Members).Any(m => ReferenceEquals(m.Function, function));

    private static bool HasRequires(FunctionSymbol function) =>
        function.InheritedPromises.Any(promise => TreeReader.Has(promise.Line, TokenKind.RequiresKeyword))
        || function.Declaration is { } declaration
        && declaration.ChildNodes().Any(n => n.Kind == SyntaxKind.Promise && TreeReader.Has(n, TokenKind.RequiresKeyword));

    private AgniType CheckFunctionExpression(SyntaxNode node)
    {
        if (_promise is not null)
        {
            ReportNotYetSupported(node.FirstToken.Span, "An inline function inside a promise is");
            return AgniType.Error;
        }

        var parameters = new List<ParameterSymbol>();
        bool broken = false;
        SyntaxNode? parameterList = node.ChildNode(SyntaxKind.ParameterList);
        foreach (SyntaxNode parameter in parameterList?.ChildNodes().Where(n => n.Kind == SyntaxKind.Parameter) ?? [])
        {
            if (TreeReader.FirstTokenOf(parameter, TokenKind.MutKeyword, TokenKind.OwnedKeyword) is { IsMissing: false } marker)
            {
                ReportNotYetSupported(marker.Span, $"A '{TextOf(marker)}' parameter on an inline function (function types with 'mut' or 'owned' parameters are not decided yet) is");
                broken = true;
            }

            ParameterSymbol symbol = DeclareParameterSymbol(parameter, node);
            broken |= symbol.Type.IsError;
            parameters.Add(symbol);
        }

        AgniType returnType = AgniType.Nothing;
        SyntaxNode? returnTypeNode = node.ChildNode(SyntaxKind.ReturnType);
        if (returnTypeNode?.ChildNode(SyntaxKind.TypeReference) is { } typeReference)
        {
            returnType = ResolveType(typeReference);
            if (returnType == AgniType.Nothing && !_broken.Contains(returnTypeNode))
            {
                ReportNothingWritten(returnTypeNode, parameterList);
                returnType = AgniType.Error;
            }
        }

        var function = new FunctionSymbol("inline function", parameters, returnType, isPublic: false, node, node.FirstToken.Span);
        _symbols[node] = function;
        CheckInlineBody(node, function);
        AgniType type = CollectionTypes.FunctionOf([.. parameters.Select(p => p.Type)], returnType);
        return broken ? AgniType.Error : type;
    }

    private void CheckInlineBody(SyntaxNode node, FunctionSymbol function)
    {
        if (TreeReader.Block(node) is not { Kind: SyntaxKind.Block } body || _body is null)
        {
            _captures[node] = [];
            return;
        }

        BodyContext? outerBody = _body;
        Scope outerScope = _scope;
        SyntaxNode? outerFinal = _finalStatementOfValueFunction;
        PromiseContext? outerPromise = _promise;
        var inline = new InlineFunction(node);
        _inlineFunctions.Push(inline);
        _body = new BodyContext("the inline function", function.ReturnType, IsTest: false, node, null)
        {
            TypeParameters = outerBody.TypeParameters,
            Owner = outerBody.Owner,
            RuleDeclaration = outerBody.RuleDeclaration,
            RuleFunction = outerBody.RuleFunction,
        };
        _promise = null;
        _scope = new Scope(ScopeKind.Function, outerScope);
        foreach (ParameterSymbol parameter in function.Parameters)
        {
            DeclareLocal(parameter);
        }

        _finalStatementOfValueFunction = null;
        AgniType returnType = function.ReturnType;
        if (returnType.Kind is TypeKind.Nothing or TypeKind.Error)
        {
            CheckStatements(body);
        }
        else
        {
            (AgniType? type, SyntaxNode? value) = CheckValueBlock(body, returnType);
            if (value is not null && type is not null && type.Kind != TypeKind.Nothing)
            {
                ExpectType(returnType, type, value, $"This inline function gives back {returnType}");
            }
            else if (type is not null && !_body.MisplacedYield && !HasSyntaxErrors(body) && !EndsWithReturn(body))
            {
                Report(
                    DiagnosticCodes.MissingReturn,
                    node.FirstToken.Span,
                    $"This inline function gives back {returnType}, so its last line must be that value, as in 'fn(x: Int) -> Int {{ x * 2 }}', or a 'return'.",
                    body.LastToken is { IsMissing: false } close ? [Related(close.Span, "the inline function can reach its end here without a value")] : null);
            }
        }

        CheckOwnershipFlow(body);
        _inlineFunctions.Pop();
        _captures[node] = [.. inline.Captures];
        _scope = outerScope;
        _body = outerBody;
        _finalStatementOfValueFunction = outerFinal;
        _promise = outerPromise;
        foreach (Symbol captured in inline.Captures)
        {
            RecordGenericRule(node, captured.Type, GenericTypeRule.InlineCapture);
        }
    }

    private void NoteNameUse(SyntaxNode at, Symbol symbol)
    {
        if (_inlineFunctions.Count == 0 || symbol is not (LocalSymbol or ParameterSymbol or FieldSymbol))
        {
            return;
        }

        foreach (InlineFunction inline in _inlineFunctions)
        {
            if (inline.Declared.Contains(symbol))
            {
                return;
            }

            if (inline.Captures.Contains(symbol))
            {
                continue;
            }

            inline.Captures.Add(symbol);
            if (inline.Refused.Contains(symbol) || !ReferenceEquals(inline, _inlineFunctions.Peek()))
            {
                continue;
            }

            string? problem = symbol switch
            {
                FieldSymbol => null,
                LocalSymbol { Kind: SymbolKind.VarVariable } => $"'{symbol.Name}' is a 'var' of the function around this inline function, and an inline function may read only frozen values. Copy it into a 'let' first ('let {symbol.Name}_now = {symbol.Name}'), or pass it in as an argument.",
                ParameterSymbol { Marker: ParameterMarker.Mut } => $"'{symbol.Name}' is a 'mut' parameter, which can change, and an inline function may read only frozen values. Copy it into a 'let' first, or pass it in as an argument.",
                ParameterSymbol { Marker: ParameterMarker.Owned } => $"'{symbol.Name}' is an 'owned' parameter, which can change, and an inline function may read only frozen values. Copy it into a 'let' first, or pass it in as an argument.",
                _ => string.Empty,
            };
            if (problem is null)
            {
                inline.Refused.Add(symbol);
                ReportNotYetSupported(at.Span, $"Reading the field '{symbol.Name}' of the record inside an inline function is");
            }
            else if (problem.Length > 0)
            {
                inline.Refused.Add(symbol);
                Report(DiagnosticCodes.FunctionValueReachesOut, at.Span, problem, RelatedTo(symbol, "declared here"));
            }
        }
    }

    private bool ReportChangeFromInline(SyntaxNode place, Symbol symbol)
    {
        if (_inlineFunctions.Count == 0 || _inlineFunctions.Peek().Declared.Contains(symbol)
            || symbol is not (LocalSymbol or ParameterSymbol or FieldSymbol))
        {
            return false;
        }

        if (_inlineFunctions.Peek().Refused.Contains(symbol))
        {
            return true;
        }

        _inlineFunctions.Peek().Refused.Add(symbol);
        Report(
            DiagnosticCodes.FunctionValueReachesOut,
            place.Span,
            $"An inline function cannot change '{symbol.Name}', which belongs to the function around it; an inline function never changes anything outside itself. Give the new value back as its result instead.",
            RelatedTo(symbol, "declared here"));
        return true;
    }

    private AgniType CheckFunctionValueCall(SyntaxNode call, Symbol symbol, SyntaxNode[] arguments, SyntaxNode? argumentList)
    {
        AgniType type = symbol.Type;
        var parameters = type.Parameters
            .Select((p, i) => new ParameterSymbol((i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture), p, ParameterMarker.None, null, default))
            .ToList();
        var function = new FunctionSymbol(symbol.Name, parameters, type.Element!, isPublic: false, declaration: null, nameSpan: symbol.NameSpan, isBuiltIn: true)
        {
            ValueOf = symbol,
        };
        _symbols[call] = function;
        foreach (SyntaxNode argument in arguments)
        {
            if (argument.ChildToken(TokenKind.Colon) is not null
                && argument.ChildTokens().FirstOrDefault(t => t.Kind is TokenKind.Name or TokenKind.TypeName) is { IsMissing: false } label)
            {
                Report(
                    DiagnosticCodes.ArgumentNameMismatch,
                    label.Span,
                    $"'{symbol.Name}' is a function value of type {type}; its parameters have no names, so its arguments are given without labels.",
                    fixes: TreeReader.FirstExpression(argument) is { } value
                        ? [new SuggestedFix("Remove the label", [new TextEdit(Location(TextSpan.FromBounds(label.Span.Start, value.Span.Start)), string.Empty)], isMachineSafe: true)]
                        : null);
                CheckArgumentsQuietly(arguments);
                return AgniType.Error;
            }
        }

        CheckArguments(call, function, arguments, argumentList);
        return type.Element!;
    }

    private void NoteSnapshotLoop(SyntaxNode statement, SyntaxNode source, SyntaxNode? body)
    {
        SyntaxNode place = TreeReader.Unwrap(source);
        if (body is null || place.Kind != SyntaxKind.NameExpression || _symbols.GetValueOrDefault(place) is not { } symbol
            || symbol is not (LocalSymbol or ParameterSymbol) || symbol.Type.Kind != TypeKind.List)
        {
            return;
        }

        foreach (SyntaxNode node in body.DescendantNodesAndSelf())
        {
            SyntaxNode? changed = node.Kind switch
            {
                SyntaxKind.AssignmentStatement => TreeReader.Unwrap(node.ChildNodes().First()),
                SyntaxKind.Argument when new ArgumentSyntax(node).Marker is { IsMissing: false } => TreeReader.FirstExpression(node) is { } value ? TreeReader.Unwrap(value) : null,
                SyntaxKind.CallExpression when _symbols.GetValueOrDefault(node) is FunctionSymbol { ChangesOwner: true }
                    && node.ChildNodes().First() is { Kind: SyntaxKind.FieldAccessExpression } callee
                    && TreeReader.FirstExpression(callee) is { } receiver => TreeReader.Unwrap(receiver),
                _ => null,
            };
            if (changed is { Kind: SyntaxKind.NameExpression } && ReferenceEquals(_symbols.GetValueOrDefault(changed), symbol))
            {
                _snapshotLoops.Add(statement);
                return;
            }
        }
    }

    private sealed class InlineFunction(SyntaxNode node)
    {
        public SyntaxNode Node { get; } = node;

        public HashSet<Symbol> Declared { get; } = new(ReferenceEqualityComparer.Instance);

        public List<Symbol> Captures { get; } = [];

        public HashSet<Symbol> Refused { get; } = new(ReferenceEqualityComparer.Instance);
    }
}
