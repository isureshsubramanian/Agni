using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private readonly Dictionary<SyntaxNode, IReadOnlyList<AgniType>> _typeArguments = new(ReferenceEqualityComparer.Instance);

    private IReadOnlyList<AgniType> _typeParameters = [];

    private List<AgniType> DeclareTypeParameters(SyntaxNode function)
    {
        if (function.ChildNode(SyntaxKind.GenericParameterList) is not { } list || _broken.Contains(list))
        {
            return [];
        }

        var declared = new List<AgniType>();
        foreach (SyntaxNode parameter in list.ChildNodes().Where(n => n.Kind == SyntaxKind.GenericParameter))
        {
            SyntaxToken? nameToken = TreeReader.NameToken(parameter);
            if (nameToken is null || nameToken.IsMissing)
            {
                continue;
            }

            string name = TextOf(nameToken);
            if (nameToken.Kind != TokenKind.TypeName)
            {
                ReportTypeNameStyle(nameToken, "a type parameter");
            }

            if (declared.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal)) is not null)
            {
                Report(DiagnosticCodes.TypeDeclaredTwice, nameToken.Span, $"The type parameter '{name}' is already declared in this list; give each one its own name.");
                continue;
            }

            if (AgniType.FromName(name) is not null || LaterFeatureTypes.Contains(name) || _dataTypes.ContainsKey(name) || TypeParameterLimit.IsBuiltInName(name)
                || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal) || IsJsonTypeName(name) || BuiltInTypes.IsCaseName(name))
            {
                string what = _dataTypes.TryGetValue(name, out DataTypeSymbol? data)
                    ? $"the {(data.IsChoice ? "choice" : "record")} '{name}' of this file"
                    : $"the built-in type or case '{name}'";
                Report(DiagnosticCodes.TypeDeclaredTwice, nameToken.Span, $"'{name}' is already {what}; a type parameter needs a name of its own, such as T.");
                continue;
            }

            AgniType type = AgniType.ForTypeParameter(name, declared.Count, DeclareLimit(parameter, name));
            declared.Add(type);
            _limitDeclarations.Add(type, nameToken);
        }

        if (declared.Count > 0 && TreeReader.NameToken(function) is { IsMissing: false } functionName
            && string.Equals(TextOf(functionName), MainName, StringComparison.Ordinal))
        {
            Report(DiagnosticCodes.MainShape, list.Span, "'main' has no type parameters. It is written 'fn main()' or 'fn main() -> Int'.");
        }

        return declared;
    }

    private AgniType? FindTypeParameter(string name) =>
        _typeParameters.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.Ordinal));

    private AgniType? ResolveF11Type(SyntaxNode typeReference, SyntaxToken nameToken, string name)
    {
        SyntaxNode? argumentList = typeReference.ChildNode(SyntaxKind.TypeArgumentList);
        SyntaxNode[] arguments = argumentList is null ? [] : [.. new TypeSyntax(typeReference).Arguments];
        if (FindTypeParameter(name) is { } parameter)
        {
            if (argumentList is not null)
            {
                ReportTypeArgumentsShape(typeReference, $"'{name}' is a type parameter, so it takes nothing in < >; write '{name}'.");
                return AgniType.Error;
            }

            return parameter;
        }

        if (_dataTypes.TryGetValue(name, out DataTypeSymbol? data))
        {
            if (_brokenGenericData.Contains(data) || data.HasExpandingFields)
            {
                return AgniType.Error;
            }

            if (data.TypeParameters.Count > 0)
            {
                _symbols[typeReference] = data;
                return ResolveGenericData(data, typeReference, argumentList);
            }
        }

        if (string.Equals(name, CollectionTypes.SetName, StringComparison.Ordinal))
        {
            return ResolveSetType(typeReference, arguments);
        }

        bool isList = string.Equals(name, CollectionTypes.ListName, StringComparison.Ordinal);
        bool isMap = string.Equals(name, CollectionTypes.MapName, StringComparison.Ordinal);
        if (!isList && !isMap)
        {
            if (argumentList is not null && (AgniType.FromName(name) is not null || _dataTypes.ContainsKey(name)
                || _rangeTypes.ContainsKey(name) || _interfaces.ContainsKey(name)
                || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal) || IsJsonTypeName(name)))
            {
                foreach (SyntaxNode argument in arguments)
                {
                    ResolveType(argument);
                }

                ReportTypeArgumentsShape(typeReference, $"'{name}' takes nothing in < >; write '{name}'.");
                return AgniType.Error;
            }

            return null;
        }

        int wanted = isList ? 1 : 2;
        AgniType[] resolved = [.. arguments.Select(ResolveValueTypeArgument)];
        if (resolved.Length != wanted)
        {
            string written = resolved.Length switch
            {
                0 => "no types",
                1 => "one type",
                _ => $"{resolved.Length} types",
            };
            ReportTypeArgumentsShape(
                typeReference,
                isList
                    ? $"A list is written with the type of its items in < >, as in 'List<Int>'; here it has {written}."
                    : $"A map is written with the type of its keys and the type of its values, as in 'Map<Text, Int>'; here it has {written}.");
            return AgniType.Error;
        }

        if (resolved.Any(t => t.IsError))
        {
            return AgniType.Error;
        }

        if (isList)
        {
            return CollectionTypes.ListOf(resolved[0]);
        }

        if (!CollectionTypes.IsKeyType(resolved[0]))
        {
            ReportNotYetSupported(arguments[0].Span, $"A map whose keys are {resolved[0]} (keys may be Int, Text, Byte, Bool or range types based on those types; which other types may be keys is not decided yet) is");
            return AgniType.Error;
        }

        return CollectionTypes.MapOf(resolved[0], resolved[1]);
    }

    private AgniType ResolveValueTypeArgument(SyntaxNode argument)
    {
        AgniType type = ResolveType(argument);
        if (type.Kind != TypeKind.Nothing)
        {
            return type;
        }

        ReportNothingAsValueType(argument, "An item of a list or map");
        return AgniType.Error;
    }

    private void ReportTypeArgumentsShape(SyntaxNode typeReference, string message) =>
        Report(DiagnosticCodes.TypeArgumentsShape, typeReference.Span, message);

    private AgniType CheckGenericArguments(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList, SyntaxToken nameToken, AgniType? expectedResult)
    {
        var bindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        if (arguments.Length != function.Parameters.Count)
        {
            CheckArguments(call, function, arguments, argumentList);
            return AgniType.Error;
        }

        int before = _diagnostics.Count;
        bool broken = false;
        var origins = new Dictionary<AgniType, TextSpan>(ReferenceEqualityComparer.Instance);
        if (function.Foreign is not null && expectedResult is not null)
        {
            Unify(function.ReturnType, expectedResult, bindings, function.TypeParameters);
        }

        var rangeBindings = new GenericRangeBindings(bindings.Keys);
        if (expectedResult is { IsError: false, Kind: not TypeKind.Range }
            && function.ReturnType.Kind != TypeKind.TypeParameter)
        {
            Unify(function.ReturnType, expectedResult, rangeBindings.Written, function.TypeParameters);
        }

        var hintBindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        if (expectedResult is { IsError: false })
        {
            Unify(function.ReturnType, expectedResult, hintBindings, function.TypeParameters);
        }

        var hintRanges = new GenericRangeBindings([.. hintBindings.Keys]);
        for (int j = 0; j < arguments.Length && j < function.Parameters.Count; j++)
        {
            if (PeekHintType(TreeReader.FirstExpression(arguments[j])) is { IsError: false } peeked)
            {
                Unify(function.Parameters[j].Type, peeked, hintBindings, function.TypeParameters, hintRanges);
            }
        }

        for (int j = 0; j < arguments.Length; j++)
        {
            if (function.Parameters[j].Marker == ParameterMarker.Mut && PeekHintType(TreeReader.FirstExpression(arguments[j])) is { IsError: false } changed)
            {
                Unify(function.Parameters[j].Type, changed, bindings, function.TypeParameters, rangeBindings, invariant: true);
            }
        }

        var given = new List<(SyntaxNode Argument, ParameterSymbol Parameter, SyntaxNode Value, AgniType? Type)>();
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode argument = arguments[i];
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            ParameterSymbol parameter = function.Parameters[i];
            AgniType? expected = Substitute(parameter.Type, bindings, function.TypeParameters, out bool complete);
            foreach (var (param, bound) in bindings)
            {
                hintBindings[param] = bound;
            }

            if (value is not null && expected is not null && parameter.Marker == ParameterMarker.None
                && DeferGenericContext(value, parameter.Type, expected, bindings, rangeBindings))
            {
                CheckArgumentLabel(argument, parameter, function);
                given.Add((argument, parameter, value, null));
                continue;
            }

            AgniType? slotHint = SubstituteHint(parameter.Type, hintBindings, function.TypeParameters);
            AgniType type = value is null
                ? AgniType.Error
                : complete
                    ? CheckValue(value, GenericSlotContext(value, parameter.Type, expected, rangeBindings))
                    : WithGenericHintContext(
                        slotHint,
                        null,
                        (function.Name, parameter.Name.Length > 0 ? parameter.Name : "item", slotHint),
                        () => CheckValue(value, null));
            if (value is null)
            {
                broken = true;
                continue;
            }

            broken |= type.IsError;
            Unify(parameter.Type, type, bindings, function.TypeParameters, rangeBindings, invariant: parameter.Marker == ParameterMarker.Mut);
            foreach (AgniType bound in bindings.Keys)
            {
                origins.TryAdd(bound, value.Span);
            }

            CheckArgumentLabel(argument, parameter, function);
            given.Add((argument, parameter, value, type));
        }

        foreach (var (argument, parameter, value, checkedType) in given)
        {
            AgniType? wanted = Substitute(parameter.Type, bindings, function.TypeParameters, out _);
            AgniType type = checkedType ?? CheckValue(value, wanted);
            broken |= type.IsError;
            if (wanted is not null
                && (ReportMutInterfaceArgument(argument, type, parameter, function, value, wanted)
                    || ReportMutRangeArgument(argument, type, parameter, function, value, wanted)
                    || !ExpectType(wanted, type, value, $"Parameter '{parameter.Name}' of '{function.Name}' is {wanted}")))
            {
                broken = true;
                continue;
            }

            CheckArgumentMarker(argument, value, type, parameter, function);
        }

        AgniType? missing = function.TypeParameters.FirstOrDefault(t => !bindings.ContainsKey(t));
        if (missing is not null)
        {
            if (!broken && _diagnostics.Count == before)
            {
                Report(
                    DiagnosticCodes.TypeParameterNotKnown,
                    nameToken.Span,
                    $"Agni cannot tell what '{missing.Name}' is in this call of '{function.Name}': no argument says it. Pass an argument whose type names it.",
                    [Related(function, "the function is declared here")]);
            }

            return AgniType.Error;
        }

        if (broken || _diagnostics.Count != before)
        {
            return AgniType.Error;
        }

        foreach (AgniType parameter in function.TypeParameters)
        {
            if (!CheckLimitArgument(parameter, bindings[parameter], origins.GetValueOrDefault(parameter, nameToken.Span), function))
            {
                return AgniType.Error;
            }
        }

        AgniType[] inferred = [.. function.TypeParameters.Select(t => bindings[t])];
        AgniType result = Substitute(function.ReturnType, bindings, function.TypeParameters, out _)!;
        if (result.IsError && inferred.Contains(AgniType.Nothing))
        {
            SourceFile declaringFile = _fileScope.Modules?.SourceOf(function, _file) ?? _file;
            ReportNothingInstantiation(nameToken.Span, function, new SourceLocation(declaringFile,
                function.Declaration?.ChildNode(SyntaxKind.ReturnType)?.Span ?? function.NameSpan));
            return AgniType.Error;
        }

        if (function.Foreign is { } foreign && (inferred.Any(t => ForeignGenericBinding.ArgumentType(t) is null)
            || UnsupportedGenericResult(Substitute(foreign.ReturnType, bindings, function.TypeParameters, out _)!)))
        {
            Report(DiagnosticCodes.ForeignGenericBinding, nameToken.Span, "This .NET binding requires supported, concrete type arguments.");
            return AgniType.Error;
        }

        _typeArguments[call] = inferred;
        RecordGenericUse(function, nameToken.Span, function.TypeParameters, inferred);
        return result;
    }

    private static AgniType? GenericSlotContext(SyntaxNode value, AgniType pattern, AgniType? expected, GenericRangeBindings rangeBindings)
    {
        if (pattern.Kind != TypeKind.TypeParameter || expected is not { Kind: TypeKind.Range } || rangeBindings.IsFixed(pattern))
        {
            return expected;
        }

        return expected.Plain == AgniType.Byte && TreeReader.Unwrap(value).Kind is SyntaxKind.IfExpression or SyntaxKind.MatchExpression
            ? expected
            : null;
    }

    private bool DeferGenericContext(
        SyntaxNode expression, AgniType pattern, AgniType wanted, Dictionary<AgniType, AgniType> bindings, GenericRangeBindings rangeBindings)
    {
        if (pattern.Kind == TypeKind.TypeParameter || !rangeBindings.HasOpenRange(pattern, bindings))
        {
            return false;
        }

        SyntaxNode node = TreeReader.Unwrap(expression);
        switch (node.Kind)
        {
            case SyntaxKind.ListExpression:
                return wanted is { Kind: TypeKind.List, Element.Kind: TypeKind.Range } || !TreeReader.Expressions(node).Any();
            case SyntaxKind.MapExpression:
                return !node.ChildNodes().Any(n => n.Kind == SyntaxKind.MapEntry);
            case SyntaxKind.NameExpression:
                string name = TextOf(node.FirstToken);
                return name == BuiltInTypes.None || _scope.Lookup(name) is FunctionSymbol { IsGeneric: true };
            case SyntaxKind.CallExpression when node.ChildNodes().FirstOrDefault() is { Kind: SyntaxKind.NameExpression } callee:
                return TextOf(callee.FirstToken) switch
                {
                    BuiltInTypes.Some => wanted is { Kind: TypeKind.Option, Element.Kind: TypeKind.Range },
                    BuiltInTypes.Ok => wanted is { Kind: TypeKind.Result, Element.Kind: TypeKind.Range or TypeKind.Nothing },
                    BuiltInTypes.Err => wanted is { Kind: TypeKind.Result, Failure.Kind: TypeKind.Range },
                    _ => false,
                };
            default:
                return false;
        }
    }

    private static void Unify(
        AgniType pattern, AgniType actual, Dictionary<AgniType, AgniType> bindings, IReadOnlyList<AgniType> parameters,
        GenericRangeBindings? rangeBindings = null, bool invariant = false)
    {
        if (actual.IsError)
        {
            return;
        }

        if (pattern.Kind == TypeKind.TypeParameter && parameters.Contains(pattern))
        {
            if (rangeBindings is null)
            {
                bindings.TryAdd(pattern, actual);
            }
            else
            {
                rangeBindings.Bind(pattern, actual, bindings, invariant);
            }

            return;
        }

        if (pattern.Kind != actual.Kind)
        {
            return;
        }

        switch (pattern.Kind)
        {
            case TypeKind.List:
            case TypeKind.Seq:
            case TypeKind.Option:
            case TypeKind.Set:
                UnifyPart(pattern.Element!, actual.Element!);
                break;
            case TypeKind.ForeignObject when pattern.ForeignObject == actual.ForeignObject:
                for (int i = 0; i < pattern.Parameters.Count; i++)
                {
                    UnifyPart(pattern.Parameters[i], actual.Parameters[i]);
                }

                break;
            case TypeKind.Function when pattern.Parameters.Count == actual.Parameters.Count:
                for (int i = 0; i < pattern.Parameters.Count; i++)
                {
                    UnifyPart(pattern.Parameters[i], actual.Parameters[i]);
                }

                UnifyPart(pattern.Element!, actual.Element!);
                break;
            case TypeKind.Map:
                UnifyPart(pattern.Key!, actual.Key!);
                UnifyPart(pattern.Element!, actual.Element!);
                break;
            case TypeKind.Result:
                UnifyPart(pattern.Element!, actual.Element!);
                UnifyPart(pattern.Failure!, actual.Failure!);
                break;
            case TypeKind.Record or TypeKind.Choice when pattern.Data is { } patternData && actual.Data is { } actualData
                && patternData.Definition == actualData.Definition:
                for (int i = 0; i < patternData.Arguments.Count; i++)
                {
                    UnifyPart(patternData.Arguments[i], actualData.Arguments[i]);
                }

                break;
            default:
                break;
        }

        void UnifyPart(AgniType part, AgniType given) =>
            Unify(part, given, bindings, parameters, rangeBindings, invariant: true);
    }

    private sealed class GenericRangeBindings(IEnumerable<AgniType> fixedParameters)
    {
        private readonly HashSet<AgniType> _exact = new(fixedParameters, ReferenceEqualityComparer.Instance);

        public Dictionary<AgniType, AgniType> Written { get; } = new(ReferenceEqualityComparer.Instance);

        public bool IsFixed(AgniType parameter) => _exact.Contains(parameter);

        public bool HasOpenRange(AgniType pattern, Dictionary<AgniType, AgniType> bindings)
        {
            bool open = false;
            GenericData.Replace(pattern, parameter =>
            {
                open |= !IsFixed(parameter) && bindings.GetValueOrDefault(parameter)?.Kind == TypeKind.Range;
                return parameter;
            });
            return open;
        }

        public void Bind(AgniType parameter, AgniType actual, Dictionary<AgniType, AgniType> bindings, bool invariant)
        {
            if (_exact.Contains(parameter))
            {
                return;
            }

            AgniType? prior = bindings.GetValueOrDefault(parameter);
            if (prior is not null && prior.Plain != actual.Plain)
            {
                return;
            }

            if (Written.TryGetValue(parameter, out AgniType? written) && written.Plain == actual.Plain)
            {
                bindings[parameter] = written;
                _exact.Add(parameter);
                return;
            }

            bindings[parameter] = prior is null || prior == actual || invariant ? actual : actual.Plain;
            if (invariant)
            {
                _exact.Add(parameter);
            }
        }
    }

    private static AgniType? Substitute(AgniType type, Dictionary<AgniType, AgniType> bindings, IReadOnlyList<AgniType> parameters, out bool complete)
    {
        bool done = true;
        AgniType result = GenericData.Replace(type, parameter =>
        {
            if (!parameters.Contains(parameter))
            {
                return parameter;
            }

            if (bindings.TryGetValue(parameter, out AgniType? bound))
            {
                return bound;
            }

            done = false;
            return AgniType.Error;
        });
        complete = done;
        return done ? result : null;
    }
}
