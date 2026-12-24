using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed class TypeParameterLimit
{
    public static TypeParameterLimit Ordered { get; } = new("Ordered");

    public static TypeParameterLimit Equal { get; } = new("Equal");

    internal static TypeParameterLimit Invalid { get; } = new(string.Empty);

    private TypeParameterLimit(string name) => Name = name;

    internal TypeParameterLimit(InterfaceSymbol symbol) : this(symbol.Name) => Interface = symbol;

    public string Name { get; }

    public InterfaceSymbol? Interface { get; }

    internal static bool IsBuiltInName(string name) => name is "Ordered" or "Equal";
}

internal sealed partial class FileChecker
{
    private readonly Dictionary<AgniType, SyntaxToken> _limitDeclarations = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<SyntaxNode, AgniType> _genericComparisons = new(ReferenceEqualityComparer.Instance);
    private readonly List<(AgniType Parameter, AgniType Argument, TextSpan Span)> _pendingLimits = [];
    private bool _limitsReady;

    private TypeParameterLimit? DeclareLimit(SyntaxNode parameter, string name)
    {
        if (parameter.ChildNode(SyntaxKind.TypeReference) is not { } limit)
        {
            return null;
        }

        if (_broken.Contains(limit))
        {
            return TypeParameterLimit.Invalid;
        }

        if (limit.Children is [SyntaxToken token])
        {
            string requested = TextOf(token);
            if (requested == TypeParameterLimit.Ordered.Name)
            {
                return TypeParameterLimit.Ordered;
            }

            if (requested == TypeParameterLimit.Equal.Name)
            {
                return TypeParameterLimit.Equal;
            }

            if (_interfaces.TryGetValue(requested, out InterfaceSymbol? iface))
            {
                _symbols[limit] = iface;
                return new TypeParameterLimit(iface);
            }

            if (_clashedTypeNames.Contains(requested) || _lostDeclarationNames.Contains(requested))
            {
                return TypeParameterLimit.Invalid;
            }
        }

        Report(DiagnosticCodes.InvalidTypeLimit, limit.Span,
            $"The limit on '{name}' must name an interface declared in this file, 'Ordered', or 'Equal'.",
            fixes: [new SuggestedFix("Remove this limit and review the uses of the type parameter",
                [new TextEdit(Location(TextSpan.FromBounds(parameter.ChildToken(TokenKind.Colon)!.Span.Start, limit.Span.End)), string.Empty)],
                isMachineSafe: false)]);
        return TypeParameterLimit.Invalid;
    }

    private void CheckPendingLimits()
    {
        _limitsReady = true;
        foreach ((AgniType parameter, AgniType argument, TextSpan span) in _pendingLimits)
        {
            CheckLimitArgument(parameter, argument, span);
        }

        _pendingLimits.Clear();
    }

    private bool CheckLimitArgument(AgniType parameter, AgniType argument, TextSpan span, FunctionSymbol? function = null)
    {
        if (CollectionTypes.ContainsGenericForeignObject(argument))
        {
            Report(DiagnosticCodes.ForeignGenericBinding, span, "Name the opaque .NET type explicitly so its object rules can be checked.");
            return false;
        }

        if (parameter.Limit is not { } limit)
        {
            return true;
        }

        if (argument.IsError || parameter.Limit == TypeParameterLimit.Invalid || argument.Limit == TypeParameterLimit.Invalid)
        {
            return false;
        }

        if (!_limitsReady)
        {
            _pendingLimits.Add((parameter, argument, span));
            return true;
        }

        if (limit.Interface is { } iface && (_brokenInterfaces.Contains(iface) || IsBrokenData(argument)
            || argument.Data is { } record && _declaredConformances.Contains((record.Definition, iface))))
        {
            return true;
        }

        if (ProvidesLimit(argument, limit))
        {
            return true;
        }

        string requiredBy = $"'{parameter}'";
        if (limit == TypeParameterLimit.Equal && function is not null && ContainsKeeper(argument))
        {
            SourceFile source = _fileScope.Modules?.SourceOf(function, _file) ?? _file;
            TextSpan declaration = _limitDeclarations.GetValueOrDefault(parameter)?.Span ?? function.NameSpan;
            int line = source.GetLine(declaration.Start);
            requiredBy += $" in '{function.Name}' on line {line}";
        }

        Report(DiagnosticCodes.TypeArgumentLacksLimit, span,
            $"The type '{argument}' does not provide the limit '{limit.Name}' required by {requiredBy}. Pass a value or choose a type that provides '{limit.Name}'.");
        return false;
    }

    private static bool ProvidesLimit(AgniType type, TypeParameterLimit limit)
    {
        if (type.Kind == TypeKind.TypeParameter)
        {
            return type.Limit == limit
                || limit == TypeParameterLimit.Equal && type.Limit == TypeParameterLimit.Ordered
                || limit.Interface is { } iface && type.Limit?.Interface == iface;
        }

        if (limit == TypeParameterLimit.Ordered)
        {
            return NamedProperties.IsOrdered(type);
        }

        if (limit == TypeParameterLimit.Equal)
        {
            return CollectionTypes.ProvidesEquality(type);
        }

        return limit.Interface is { } target && (type.Interface == target
            || type.Data is { IsChoice: false } record && record.Conformances.Any(c => c.Interface == target));
    }

    private bool CheckRequiredLimit(AgniType parameter, TypeParameterLimit limit, TextSpan span, string operation)
    {
        if (parameter.Limit == TypeParameterLimit.Invalid)
        {
            return false;
        }

        if (ProvidesLimit(parameter, limit))
        {
            return true;
        }

        SuggestedFix[]? fixes = null;
        if (parameter.Limit is null && _limitDeclarations.TryGetValue(parameter, out SyntaxToken? name))
        {
            fixes = [new SuggestedFix($"Add the limit '{limit.Name}' to '{parameter}'",
                [new TextEdit(Location(new TextSpan(name.Span.End, 0)), $": {limit.Name}")], isMachineSafe: true)];
        }

        string advice = parameter.Limit is null
            ? $"Write '{parameter}: {limit.Name}' in the type parameter list."
            : $"Use a type with the limit '{limit.Name}', or change the operation.";
        Report(DiagnosticCodes.TypeParameterNeedsLimit, span,
            $"{operation} needs the limit '{limit.Name}' on '{parameter}'. {advice}", fixes: fixes);
        return false;
    }

    private AgniType CheckLimitedComparison(SyntaxNode expression, SyntaxToken op, AgniType left, AgniType right)
    {
        if (left.IsError || right.IsError || left.Limit == TypeParameterLimit.Invalid || right.Limit == TypeParameterLimit.Invalid)
        {
            return AgniType.Error;
        }

        if (left != right)
        {
            Report(DiagnosticCodes.TypeMismatch, op.Span,
                $"'{TextOf(op)}' compares two values of the same type; here the left is {left} and the right is {right}.");
            return AgniType.Error;
        }

        TypeParameterLimit limit = op.Kind is TokenKind.EqualEqual or TokenKind.BangEqual
            ? TypeParameterLimit.Equal : TypeParameterLimit.Ordered;
        if (!CheckRequiredLimit(left, limit, op.Span, $"'{TextOf(op)}'"))
        {
            return AgniType.Error;
        }

        _genericComparisons[expression] = left;
        return AgniType.Bool;
    }

    private AgniType CheckLimitedMemberCall(SyntaxNode call, AgniType receiver, SyntaxToken name, SyntaxNode[] arguments)
    {
        if (receiver.Limit?.Interface is { } iface)
        {
            return CheckInterfaceCall(call, iface, name, arguments);
        }

        if (receiver.Limit != TypeParameterLimit.Invalid)
        {
            Report(DiagnosticCodes.TypeParameterNeedsLimit, name.Span,
                $"Calling '.{TextOf(name)}()' on '{receiver}' needs an interface limit that declares '{TextOf(name)}'. "
                + $"Use the name of that interface as the limit on '{receiver}', or pass the value to a function instead.");
        }

        CheckArgumentsQuietly(arguments);
        return AgniType.Error;
    }
}
