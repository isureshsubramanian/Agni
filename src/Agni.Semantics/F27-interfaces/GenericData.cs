using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

public sealed partial class DataTypeSymbol
{
    private readonly List<DataTypeSymbol> _instances = [];
    private IReadOnlyList<CaseSymbol>? _appliedCases;

    public DataTypeSymbol Definition { get; private init; } = null!;

    internal bool HasExpandingFields { get; set; }

    public IReadOnlyList<AgniType> TypeParameters { get; internal set; } = [];

    public IReadOnlyList<AgniType> TypeArguments { get; private init; } = [];

    internal AgniType Apply(IReadOnlyList<AgniType> arguments)
    {
        if (arguments.Any(static t => t.IsError || t == AgniType.Nothing))
        {
            return AgniType.Error;
        }

        DataTypeSymbol definition = Definition;
        if (arguments.SequenceEqual(definition.TypeParameters))
        {
            return definition.Type;
        }

        DataTypeSymbol? found = definition._instances.Find(instance => arguments.SequenceEqual(instance.TypeArguments));
        if (found is null)
        {
            string display = Name + "<" + string.Join(", ", arguments) + ">";
            found = new DataTypeSymbol(Name, AgniType.ForData(Type.Kind, display), IsPublic, Declaration, NameSpan)
            {
                Definition = definition,
                TypeArguments = arguments,
            };
            definition._instances.Add(found);
        }

        return found.Type;
    }

    internal AgniType Substitute(AgniType type) =>
        Definition == this ? type : GenericData.Replace(type, parameter =>
        {
            for (int i = 0; i < Definition.TypeParameters.Count; i++)
            {
                if (Definition.TypeParameters[i] == parameter)
                {
                    return TypeArguments[i];
                }
            }

            return parameter;
        });

    private IReadOnlyList<CaseSymbol> AppliedCases() => _appliedCases ??= [.. Definition.Cases.Select(original =>
    {
        var made = new CaseSymbol(original.Name, this, original.Index, original.Declaration, original.NameSpan) { JsonName = original.JsonName };
        foreach (FieldSymbol field in original.Fields)
        {
            made.Add(new FieldSymbol(field.Name, Substitute(field.Type), made, field.Index, field.Declaration, field.NameSpan) { JsonName = field.JsonName, IsJsonText = field.IsJsonText });
        }

        return made;
    })];
}

internal static class GenericData
{
    internal static IEnumerable<AgniType> InterfaceExamples(IReadOnlyList<DataTypeSymbol> dataTypes)
    {
        var resolving = new HashSet<DataTypeSymbol>(ReferenceEqualityComparer.Instance);
        foreach (DataTypeSymbol provider in dataTypes.Where(type => type.TypeParameters.Count > 0 && type.Conformances.Count > 0))
        {
            if (Example(provider) is { } example)
            {
                yield return example;
            }
        }

        AgniType? Example(DataTypeSymbol provider)
        {
            if (!resolving.Add(provider))
            {
                return null;
            }

            try
            {
                var arguments = new List<AgniType>();
                foreach (AgniType parameter in provider.TypeParameters)
                {
                    AgniType? argument = parameter.Limit?.Interface is { } iface
                        ? dataTypes.Where(type => type.Conformances.Any(c => c.Interface == iface)).Select(Example)
                            .FirstOrDefault(static example => example is not null)
                        : AgniType.IntType;
                    if (argument is null)
                    {
                        return null;
                    }

                    arguments.Add(argument);
                }

                return provider.Apply(arguments);
            }
            finally
            {
                resolving.Remove(provider);
            }
        }
    }

    internal static AgniType Replace(AgniType type, Func<AgniType, AgniType> parameter) => type.Kind switch
    {
        TypeKind.TypeParameter => parameter(type),
        TypeKind.ForeignObject => type.ForeignObject!.Apply([.. type.Parameters.Select(t => Replace(t, parameter))]),
        TypeKind.List => CollectionTypes.ListOf(Replace(type.Element!, parameter)),
        TypeKind.Seq => BuiltIns.SequenceOf(Replace(type.Element!, parameter)),
        TypeKind.Set => CollectionTypes.SetOf(Replace(type.Element!, parameter)),
        TypeKind.Map => CollectionTypes.MapOf(Replace(type.Key!, parameter), Replace(type.Element!, parameter)),
        TypeKind.Option => BuiltInTypes.OptionOf(Replace(type.Element!, parameter)),
        TypeKind.Result => BuiltInTypes.ResultOf(Replace(type.Element!, parameter), Replace(type.Failure!, parameter)),
        TypeKind.Function => CollectionTypes.FunctionOf([.. type.Parameters.Select(t => Replace(t, parameter))], Replace(type.Element!, parameter)),
        TypeKind.Record or TypeKind.Choice when type.Data is { } data && data.Arguments.Count != 0 =>
            data.Apply([.. data.Arguments.Select(t => Replace(t, parameter))]),
        _ => type,
    };
}

internal sealed partial class FileChecker
{
    private readonly HashSet<DataTypeSymbol> _brokenGenericData = new(ReferenceEqualityComparer.Instance);
    private AgniType? _genericValueHint;
    private (string? Example, string SlotName)? _unappliedConstructionContext;
    private (string FunctionName, string ParameterName, AgniType? SlotHint)? _unappliedCallContext;

    private AgniType WithGenericHintContext(
        AgniType? valueHint,
        (string? Example, string SlotName)? construction,
        (string FunctionName, string ParameterName, AgniType? SlotHint)? call,
        Func<AgniType> check)
    {
        AgniType? outerHint = _genericValueHint;
        var outerConstruction = _unappliedConstructionContext;
        var outerCall = _unappliedCallContext;
        _genericValueHint = valueHint;
        _unappliedConstructionContext = construction;
        _unappliedCallContext = call;
        try
        {
            return check();
        }
        finally
        {
            _genericValueHint = outerHint;
            _unappliedConstructionContext = outerConstruction;
            _unappliedCallContext = outerCall;
        }
    }

    private string MissingContextAdvice(string defaultAdvice, string literalText, AgniType fallbackType)
    {
        if (_unappliedConstructionContext is { } construction)
        {
            if (construction.Example is { } example)
            {
                return $"Write '{example}'.";
            }

            string name = construction.SlotName;
            for (int i = 2; _scope.Lookup(name) is not null; i++)
            {
                name = construction.SlotName + "_" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            return $"Before the call, write 'let {name}: {ShownType(fallbackType)} = {literalText}', then use '{name}' in place of this '{literalText}'.";
        }

        if (_unappliedCallContext is { } call)
        {
            AgniType slot = call.SlotHint is { IsError: false } hinted ? hinted : fallbackType;
            return $"Put it in a typed 'let' before calling '{call.FunctionName}', as in 'let {call.ParameterName}: {ShownType(slot)} = {literalText}'.";
        }

        return defaultAdvice;
    }

    private AgniType? PeekHintType(SyntaxNode? expression)
    {
        if (expression is null)
        {
            return null;
        }

        SyntaxNode node = TreeReader.Unwrap(expression);
        switch (node.Kind)
        {
            case SyntaxKind.LiteralExpression:
                return LiteralType(node) is { IsError: false } literal ? literal : null;
            case SyntaxKind.TextExpression:
                return AgniType.Text;
            case SyntaxKind.NameExpression when node.ChildNode(SyntaxKind.TypeArgumentList) is null:
            {
                SyntaxToken token = node.FirstToken;
                if (token.IsMissing)
                {
                    return null;
                }

                if (token.Kind == TokenKind.Name && _scope.Lookup(TextOf(token)) is { } symbol and not FunctionSymbol && !symbol.Type.IsError)
                {
                    return symbol.Type;
                }

                if (token.Kind == TokenKind.TypeName && _scope.Lookup(TextOf(token)) is null
                    && FindMaker(TextOf(token)) is CaseSymbol { Fields.Count: 0, Owner.TypeParameters.Count: 0 } made)
                {
                    return made.Owner.Type;
                }

                return null;
            }
            case SyntaxKind.CallExpression:
            {
                SyntaxNode? callee = node.ChildNodes().FirstOrDefault();
                if (callee?.Kind == SyntaxKind.NameExpression && TextOf(callee.FirstToken) == BuiltInTypes.Some)
                {
                    SyntaxNode[] args = node.ChildNode(SyntaxKind.ArgumentList)?.ChildNodes().Where(n => n.Kind == SyntaxKind.Argument).ToArray() ?? [];
                    if (args.Length == 1 && PeekHintType(TreeReader.FirstExpression(args[0])) is { } inner)
                    {
                        return BuiltInTypes.OptionOf(inner);
                    }
                }

                return null;
            }
            case SyntaxKind.ListExpression:
            {
                SyntaxNode? first = TreeReader.Expressions(node).FirstOrDefault();
                return PeekHintType(first) is { } item ? CollectionTypes.ListOf(item) : null;
            }
            default:
                return null;
        }
    }

    private AgniType? PeekConstructionExampleType(SyntaxNode? expression)
    {
        if (expression is null)
        {
            return null;
        }

        if (PeekHintType(expression) is { } known)
        {
            return known;
        }

        SyntaxNode node = TreeReader.Unwrap(expression);
        if (node.Kind == SyntaxKind.NameExpression && TextOf(node.FirstToken) == BuiltInTypes.None)
        {
            return BuiltInTypes.OptionOf(AgniType.IntType);
        }

        if (node.Kind == SyntaxKind.ListExpression)
        {
            return CollectionTypes.ListOf(PeekConstructionExampleType(TreeReader.Expressions(node).FirstOrDefault()) ?? AgniType.IntType);
        }

        if (node.Kind == SyntaxKind.MapExpression && !node.ChildNodes().Any(n => n.Kind == SyntaxKind.MapEntry))
        {
            return CollectionTypes.MapOf(AgniType.Text, AgniType.IntType);
        }

        if (node.Kind != SyntaxKind.CallExpression || node.ChildNodes().FirstOrDefault() is not { Kind: SyntaxKind.NameExpression } callee)
        {
            return null;
        }

        SyntaxNode? argument = node.ChildNode(SyntaxKind.ArgumentList)?.ChildNode(SyntaxKind.Argument);
        AgniType? item = argument is null ? null : PeekConstructionExampleType(TreeReader.FirstExpression(argument));
        return TextOf(callee.FirstToken) switch
        {
            BuiltInTypes.Some when item is not null => BuiltInTypes.OptionOf(item),
            BuiltInTypes.Ok when argument is null => BuiltInTypes.ResultOf(AgniType.Nothing, AgniType.Text),
            BuiltInTypes.Ok when item is not null => BuiltInTypes.ResultOf(item, AgniType.Text),
            BuiltInTypes.Err when item is not null => BuiltInTypes.ResultOf(AgniType.IntType, item),
            _ => null,
        };
    }

    private static AgniType? SubstituteHint(AgniType type, Dictionary<AgniType, AgniType> bindings, IReadOnlyList<AgniType> parameters)
    {
        bool complete = true;
        AgniType replaced = GenericData.Replace(type, parameter =>
        {
            if (!parameters.Contains(parameter))
            {
                return parameter;
            }

            if (bindings.TryGetValue(parameter, out AgniType? bound) && !bound.IsError)
            {
                return bound;
            }

            complete = false;
            return parameter;
        });
        return complete ? replaced : null;
    }

    private string ExampleTypeArgument(AgniType parameter)
    {
        if (parameter.Limit?.Interface is { } iface)
        {
            if (_typeParameters.FirstOrDefault(tp => tp.Limit?.Interface == iface) is { } matchingParameter)
            {
                return matchingParameter.Name;
            }

            foreach (DataTypeSymbol candidate in _dataTypes.Values)
            {
                if (!candidate.IsChoice && candidate.TypeParameters.Count == 0
                    && (candidate.Conformances.Any(c => c.Interface == iface) || _declaredConformances.Contains((candidate.Definition, iface))))
                {
                    return candidate.Name;
                }
            }

            if (GenericData.InterfaceExamples([.. _dataTypes.Values]).FirstOrDefault(example =>
                example.Data is { } d && (d.Definition.Conformances.Any(c => c.Interface == iface) || _declaredConformances.Contains((d.Definition, iface)))) is { } genericExample)
            {
                return genericExample.Name;
            }

            return parameter.Name;
        }

        return "Int";
    }

    private (string TypeArguments, string Example) FormatDataExample(
        SyntaxNode reference,
        DataTypeSymbol data,
        string name,
        Dictionary<AgniType, AgniType>? bindings,
        AgniType? expectedHint,
        SyntaxNode? argumentList)
    {
        DataTypeSymbol definition = data.Definition;
        IReadOnlyList<AgniType>? hintArguments = expectedHint?.Data is { } hintData && hintData.Definition == definition
            ? hintData.Arguments
            : null;
        var chosen = new string[definition.TypeParameters.Count];
        for (int i = 0; i < definition.TypeParameters.Count; i++)
        {
            AgniType parameter = definition.TypeParameters[i];
            if (bindings is not null && bindings.TryGetValue(parameter, out AgniType? bound) && !bound.IsError)
            {
                chosen[i] = bound.ToString();
            }
            else if (hintArguments is not null && i < hintArguments.Count && !hintArguments[i].IsError
                && (hintArguments[i].Kind != TypeKind.TypeParameter || _typeParameters.Contains(hintArguments[i])))
            {
                chosen[i] = hintArguments[i].ToString();
            }
            else
            {
                chosen[i] = ExampleTypeArgument(parameter);
            }
        }

        string typeArguments = "<" + string.Join(", ", chosen) + ">";
        string prefix = reference.Kind == SyntaxKind.FieldAccessExpression ? TextOf(reference) : name;
        string argsSuffix = string.Empty;
        if (argumentList is not null)
        {
            argsSuffix = TextOf(argumentList);
        }

        return (typeArguments, prefix + typeArguments + argsSuffix);
    }

    private void ReportExpandingData(IReadOnlyList<DataTypeSymbol> definitions)
    {
        var edges = new Dictionary<AgniType, List<(AgniType Target, FieldSymbol Field, bool Grows)>>(ReferenceEqualityComparer.Instance);
        foreach (DataTypeSymbol definition in definitions)
        {
            foreach (AgniType parameter in definition.TypeParameters)
            {
                edges[parameter] = [];
                foreach (FieldSymbol field in definition.Cases.SelectMany(c => c.Fields))
                {
                    foreach (AgniType part in DataTypeParts(field.Type))
                    {
                        if (part.Data is not { Arguments.Count: > 0 } applied)
                        {
                            continue;
                        }

                        for (int i = 0; i < applied.Arguments.Count; i++)
                        {
                            AgniType argument = applied.Arguments[i];
                            if (DataTypeParts(argument).Contains(parameter))
                            {
                                edges[parameter].Add((applied.Definition.TypeParameters[i], field, argument != parameter));
                            }
                        }
                    }
                }
            }
        }

        foreach (var (source, links) in edges)
        {
            foreach (var (target, field, grows) in links)
            {
                DataTypeSymbol owner = field.Owner.Owner;
                if (!grows || _brokenData.Contains(owner) || !Reaches(target, source))
                {
                    continue;
                }

                owner.HasExpandingFields = true;
                _brokenData.Add(owner);
                SyntaxNode? annotation = field.Declaration?.ChildNode(SyntaxKind.TypeReference);
                TextSpan at = annotation?.Span ?? field.NameSpan;
                Report(DiagnosticCodes.ExpandingGenericData, at,
                    $"The type of '{field.Name}' makes the type arguments grow without end. Pass the type parameter unchanged in the recursive reference.",
                    fixes: annotation is null ? null : [new SuggestedFix("Change the field to hold Text", [new TextEdit(Location(at), "Text")], isMachineSafe: false)]);
            }
        }

        bool Reaches(AgniType start, AgniType wanted)
        {
            var pending = new Queue<AgniType>();
            var seen = new HashSet<AgniType>(ReferenceEqualityComparer.Instance) { start };
            pending.Enqueue(start);
            while (pending.TryDequeue(out AgniType? next))
            {
                if (next == wanted)
                {
                    return true;
                }

                if (edges.TryGetValue(next, out var links))
                {
                    foreach (var link in links.Where(e => seen.Add(e.Target)))
                    {
                        pending.Enqueue(link.Target);
                    }
                }
            }

            return false;
        }
    }

    private static IEnumerable<AgniType> DataTypeParts(AgniType root) =>
        DataTypeParts(root, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));

    private static IEnumerable<AgniType> DataTypeParts(AgniType root, HashSet<AgniType> seen)
    {
        if (!seen.Add(root))
        {
            yield break;
        }

        yield return root;
        IEnumerable<AgniType> children = root.Data?.Arguments ?? root.Parameters;
        children = children.Concat(new[] { root.Key, root.Element, root.Failure }.OfType<AgniType>());
        foreach (AgniType child in children)
        {
            foreach (AgniType part in DataTypeParts(child, seen))
            {
                yield return part;
            }
        }
    }

    private AgniType ResolveGenericData(DataTypeSymbol data, SyntaxNode reference, SyntaxNode? argumentList)
    {
        SyntaxNode[] arguments = argumentList is null ? [] : [.. argumentList.ChildNodes().Where(n => n.Kind == SyntaxKind.TypeReference)];
        if (arguments.Length != data.TypeParameters.Count)
        {
            ReportDataArguments(reference, data, data.Name);
            return AgniType.Error;
        }

        AgniType[] types = [.. arguments.Select(argument => ResolveValueSlotType(argument, $"A type argument of '{data.Name}'"))];
        if (types.Any(t => t.IsError))
        {
            return AgniType.Error;
        }

        for (int i = 0; i < types.Length; i++)
        {
            if (!CheckLimitArgument(data.TypeParameters[i], types[i], arguments[i].Span))
            {
                return AgniType.Error;
            }
        }

        return data.Apply(types);
    }

    private void ReportDataArguments(
        SyntaxNode reference,
        DataTypeSymbol data,
        string name,
        Dictionary<AgniType, AgniType>? bindings = null,
        AgniType? expectedHint = null,
        SyntaxNode? argumentList = null)
    {
        (string replacement, string example) = FormatDataExample(reference, data, name, bindings, expectedHint, argumentList);
        SyntaxToken targetToken = reference.ChildTokens().LastOrDefault(t => t.Kind == TokenKind.TypeName) ?? reference.FirstToken;
        TextSpan span = reference.ChildNode(SyntaxKind.TypeArgumentList)?.Span ?? targetToken.Span;
        TextSpan edit = reference.ChildNode(SyntaxKind.TypeArgumentList)?.Span ?? new TextSpan(span.End, 0);
        Report(DiagnosticCodes.GenericDataArguments, span,
            $"'{name}' needs {data.TypeParameters.Count} type argument{(data.TypeParameters.Count == 1 ? string.Empty : "s")}. Write the types between '<' and '>', as in '{example}'.",
            fixes: [new SuggestedFix($"Write the type arguments, for example '{replacement}'", [new TextEdit(Location(edit), replacement)], isMachineSafe: false)]);
    }

    private AgniType? ExplicitDataConstruction(SyntaxNode callee, CaseSymbol made)
    {
        if (callee.ChildNode(SyntaxKind.TypeArgumentList) is not { } list)
        {
            return null;
        }

        if (_broken.Contains(list))
        {
            return AgniType.Error;
        }

        if (made.Owner.TypeParameters.Count == 0)
        {
            Report(DiagnosticCodes.TypeArgumentsShape, list.Span, $"'{made.Name}' takes no type arguments.",
                fixes: [new SuggestedFix("Remove the type arguments", [new TextEdit(Location(list.Span), string.Empty)], isMachineSafe: false)]);
            return AgniType.Error;
        }

        return ResolveGenericData(made.Owner, callee, list);
    }

    private AgniType CheckGenericConstruction(SyntaxNode call, SyntaxNode callee, CaseSymbol made, SyntaxNode[] arguments, AgniType? expected)
    {
        var bindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        var rangeBindings = new GenericRangeBindings([]);
        IReadOnlyList<AgniType> parameters = made.Owner.TypeParameters;
        if (expected is { IsError: false })
        {
            Unify(made.Owner.Type, expected, rangeBindings.Written, parameters);
        }

        AgniType? expectedHint = expected ?? _genericValueHint;
        SyntaxNode? argumentList = call.ChildNode(SyntaxKind.ArgumentList);
        var hintBindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        if (expectedHint is { IsError: false })
        {
            Unify(made.Owner.Type, expectedHint, hintBindings, parameters);
        }

        for (int j = 0; j < arguments.Length && j < made.Fields.Count; j++)
        {
            if (PeekHintType(TreeReader.FirstExpression(arguments[j])) is { IsError: false } peeked)
            {
                Unify(made.Fields[j].Type, peeked, hintBindings, parameters);
            }
        }

        var exampleHints = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        for (int j = 0; j < arguments.Length; j++)
        {
            if (PeekConstructionExampleType(TreeReader.FirstExpression(arguments[j])) is { } exampleType)
            {
                Unify(made.Fields[j].Type, exampleType, exampleHints, parameters);
            }
        }

        int before = _diagnostics.Count;
        bool broken = false;
        bool orderReported = false;
        var given = new List<(SyntaxNode Value, FieldSymbol Field, AgniType? Actual)>();
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = new ArgumentSyntax(arguments[i]);
            FieldSymbol field = made.Fields[i];
            RejectFieldMarker(argument);
            int beforeLabel = _diagnostics.Count;
            orderReported |= CheckFieldLabel(made, field, argument.Label, argument.Value, orderReported);
            AgniType? wanted = Substitute(field.Type, bindings, parameters, out bool fieldComplete);
            foreach (var (param, bound) in bindings)
            {
                hintBindings[param] = bound;
            }

            if (wanted is not null && !orderReported && _diagnostics.Count == beforeLabel
                && DeferGenericContext(argument.Value, field.Type, wanted, bindings, rangeBindings))
            {
                given.Add((argument.Value, field, null));
                continue;
            }

            AgniType? slotHint = SubstituteHint(field.Type, hintBindings, parameters);
            (string? Example, string SlotName)? constructionContext = null;
            if (!fieldComplete)
            {
                var exampleBindings = new Dictionary<AgniType, AgniType>(hintBindings, ReferenceEqualityComparer.Instance);
                foreach ((AgniType parameter, AgniType exampleType) in exampleHints)
                {
                    exampleBindings.TryAdd(parameter, exampleType);
                }

                (string typeArguments, string example) = FormatDataExample(callee, made.Owner, made.Name, exampleBindings, expectedHint, argumentList);
                constructionContext = (typeArguments.Contains("??", StringComparison.Ordinal) ? null : example, field.Name);
            }

            AgniType actual = WithGenericHintContext(
                wanted ?? slotHint,
                constructionContext,
                null,
                () => CheckValue(argument.Value, GenericSlotContext(argument.Value, field.Type, wanted, rangeBindings)));
            if (orderReported || _diagnostics.Count != beforeLabel || actual.IsError)
            {
                broken = true;
                continue;
            }

            Unify(field.Type, actual, bindings, parameters, rangeBindings);
            given.Add((argument.Value, field, actual));
        }

        if (broken || _diagnostics.Count != before)
        {
            return AgniType.Error;
        }

        if (parameters.Any(parameter => bindings.GetValueOrDefault(parameter) == AgniType.Nothing))
        {
            ReportNothingAsValueType(callee, $"A type argument of '{made.Owner.Name}'");
            return AgniType.Error;
        }

        foreach (var (value, field, checkedType) in given)
        {
            AgniType? wanted = Substitute(field.Type, bindings, parameters, out _);
            AgniType actual = checkedType ?? CheckValue(value, wanted);
            if (actual.IsError || (wanted is not null && !ExpectType(wanted, actual, value, $"Field '{field.Name}' of '{made.Name}' is {wanted}")))
            {
                return AgniType.Error;
            }
        }

        if (parameters.Any(parameter => !bindings.ContainsKey(parameter)))
        {
            ReportDataArguments(callee, made.Owner, made.Name, bindings, expectedHint, argumentList);
            return AgniType.Error;
        }

        foreach (AgniType parameter in parameters)
        {
            if (!CheckLimitArgument(parameter, bindings[parameter], callee.Span))
            {
                return AgniType.Error;
            }
        }

        AgniType[] inferred = [.. parameters.Select(parameter => bindings[parameter])];
        RecordProviderLimits(callee.Span, parameters, inferred, call);
        AgniType type = made.Owner.Apply(inferred);
        _symbols[call] = _symbols[callee] = type.Data!.Cases[made.Index];
        return type;
    }
}
