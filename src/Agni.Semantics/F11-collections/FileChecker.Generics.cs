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

            if (parameter.ChildNode(SyntaxKind.TypeReference) is { } limit)
            {
                ReportNotYetSupported(TextSpan.FromBounds(parameter.ChildToken(TokenKind.Colon)?.Span.Start ?? limit.Span.Start, limit.Span.End), "Limiting a type parameter to an interface, as in 'T: Ordered', is");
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

            if (AgniType.FromName(name) is not null || LaterFeatureTypes.Contains(name) || _dataTypes.ContainsKey(name)
                || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal) || BuiltInTypes.IsCaseName(name))
            {
                string what = _dataTypes.TryGetValue(name, out DataTypeSymbol? data)
                    ? $"the {(data.IsChoice ? "choice" : "record")} '{name}' of this file"
                    : $"the built-in type or case '{name}'";
                Report(DiagnosticCodes.TypeDeclaredTwice, nameToken.Span, $"'{name}' is already {what}; a type parameter needs a name of its own, such as T.");
                continue;
            }

            declared.Add(AgniType.ForTypeParameter(name, declared.Count));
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

        if (string.Equals(name, CollectionTypes.SetName, StringComparison.Ordinal))
        {
            return ResolveSetType(typeReference, arguments);
        }

        bool isList = string.Equals(name, CollectionTypes.ListName, StringComparison.Ordinal);
        bool isMap = string.Equals(name, CollectionTypes.MapName, StringComparison.Ordinal);
        if (!isList && !isMap)
        {
            if (argumentList is not null && (AgniType.FromName(name) is not null || _dataTypes.ContainsKey(name)
                || string.Equals(name, BuiltInTypes.ForeignErrorName, StringComparison.Ordinal)))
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
            ReportNotYetSupported(arguments[0].Span, $"A map whose keys are {resolved[0]} (keys may be Int, Text, Byte or Bool; which other types may be keys is not decided yet) is");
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

    private AgniType CheckGenericArguments(SyntaxNode call, FunctionSymbol function, SyntaxNode[] arguments, SyntaxNode? argumentList, SyntaxToken nameToken)
    {
        var bindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        if (arguments.Length != function.Parameters.Count)
        {
            CheckArguments(call, function, arguments, argumentList);
            return AgniType.Error;
        }

        bool broken = false;
        for (int i = 0; i < arguments.Length; i++)
        {
            SyntaxNode argument = arguments[i];
            SyntaxNode? value = TreeReader.FirstExpression(argument);
            ParameterSymbol parameter = function.Parameters[i];
            AgniType? expected = Substitute(parameter.Type, bindings, function, out bool complete);
            AgniType type = value is null ? AgniType.Error : CheckValue(value, complete ? expected : null);
            if (value is null)
            {
                broken = true;
                continue;
            }

            broken |= type.IsError;
            Unify(parameter.Type, type, bindings, function);
            AgniType wanted = Substitute(parameter.Type, bindings, function, out complete)!;
            CheckArgumentLabel(argument, parameter, function);
            if (complete && !ExpectType(wanted, type, value, $"Parameter '{parameter.Name}' of '{function.Name}' is {wanted}"))
            {
                broken = true;
            }

            CheckArgumentMarker(argument, value, type, parameter, function);
        }

        AgniType? missing = function.TypeParameters.FirstOrDefault(t => !bindings.ContainsKey(t));
        if (missing is not null)
        {
            if (!broken)
            {
                Report(
                    DiagnosticCodes.TypeParameterNotKnown,
                    nameToken.Span,
                    $"Agni cannot tell what '{missing.Name}' is in this call of '{function.Name}': no argument says it. Pass an argument whose type names it.",
                    [Related(function.NameSpan, "the function is declared here")]);
            }

            return AgniType.Error;
        }

        _typeArguments[call] = [.. function.TypeParameters.Select(t => bindings[t])];
        return broken ? AgniType.Error : Substitute(function.ReturnType, bindings, function, out _)!;
    }

    private static void Unify(AgniType pattern, AgniType actual, Dictionary<AgniType, AgniType> bindings, FunctionSymbol function)
    {
        if (actual.IsError)
        {
            return;
        }

        if (pattern.Kind == TypeKind.TypeParameter && function.TypeParameters.Contains(pattern))
        {
            bindings.TryAdd(pattern, actual);
            return;
        }

        if (pattern.Kind != actual.Kind)
        {
            return;
        }

        switch (pattern.Kind)
        {
            case TypeKind.List:
            case TypeKind.Option:
            case TypeKind.Set:
                Unify(pattern.Element!, actual.Element!, bindings, function);
                break;
            case TypeKind.Function when pattern.Parameters.Count == actual.Parameters.Count:
                for (int i = 0; i < pattern.Parameters.Count; i++)
                {
                    Unify(pattern.Parameters[i], actual.Parameters[i], bindings, function);
                }

                Unify(pattern.Element!, actual.Element!, bindings, function);
                break;
            case TypeKind.Map:
                Unify(pattern.Key!, actual.Key!, bindings, function);
                Unify(pattern.Element!, actual.Element!, bindings, function);
                break;
            case TypeKind.Result:
                Unify(pattern.Element!, actual.Element!, bindings, function);
                Unify(pattern.Failure!, actual.Failure!, bindings, function);
                break;
            default:
                break;
        }
    }

    private static AgniType? Substitute(AgniType type, Dictionary<AgniType, AgniType> bindings, FunctionSymbol function, out bool complete)
    {
        bool done = true;
        AgniType Walk(AgniType t)
        {
            switch (t.Kind)
            {
                case TypeKind.TypeParameter when function.TypeParameters.Contains(t):
                    if (bindings.TryGetValue(t, out AgniType? bound))
                    {
                        return bound;
                    }

                    done = false;
                    return AgniType.Error;
                case TypeKind.List:
                    return CollectionTypes.ListOf(Walk(t.Element!));
                case TypeKind.Set:
                    return CollectionTypes.SetOf(Walk(t.Element!));
                case TypeKind.Function:
                    return CollectionTypes.FunctionOf([.. t.Parameters.Select(Walk)], Walk(t.Element!));
                case TypeKind.Map:
                    return CollectionTypes.MapOf(Walk(t.Key!), Walk(t.Element!));
                case TypeKind.Option:
                    return BuiltInTypes.OptionOf(Walk(t.Element!));
                case TypeKind.Result:
                    return BuiltInTypes.ResultOf(Walk(t.Element!), Walk(t.Failure!));
                default:
                    return t;
            }
        }

        AgniType result = Walk(type);
        complete = done;
        return done ? result : null;
    }
}
