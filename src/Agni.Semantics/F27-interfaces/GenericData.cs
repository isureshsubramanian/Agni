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
        var made = new CaseSymbol(original.Name, this, original.Index, original.Declaration, original.NameSpan);
        foreach (FieldSymbol field in original.Fields)
        {
            made.Add(new FieldSymbol(field.Name, Substitute(field.Type), made, field.Index, field.Declaration, field.NameSpan));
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

    private static IEnumerable<AgniType> DataTypeParts(AgniType root)
    {
        yield return root;
        IEnumerable<AgniType> children = root.Data?.Arguments ?? root.Parameters;
        children = children.Concat(new[] { root.Key, root.Element, root.Failure }.OfType<AgniType>());
        foreach (AgniType child in children)
        {
            foreach (AgniType part in DataTypeParts(child))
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

    private void ReportDataArguments(SyntaxNode reference, DataTypeSymbol data, string name)
    {
        string example = name + "<" + string.Join(", ", data.TypeParameters.Select(_ => "Int")) + ">";
        TextSpan span = reference.ChildNode(SyntaxKind.TypeArgumentList)?.Span ?? reference.FirstToken.Span;
        TextSpan edit = reference.ChildNode(SyntaxKind.TypeArgumentList)?.Span ?? new TextSpan(span.End, 0);
        string replacement = example[name.Length..];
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

    private AgniType CheckGenericConstruction(SyntaxNode call, SyntaxNode callee, CaseSymbol made, SyntaxNode[] arguments)
    {
        var bindings = new Dictionary<AgniType, AgniType>(ReferenceEqualityComparer.Instance);
        IReadOnlyList<AgniType> parameters = made.Owner.TypeParameters;
        int before = _diagnostics.Count;
        bool broken = false;
        bool orderReported = false;
        var given = new List<(SyntaxNode Value, FieldSymbol Field, AgniType Actual)>();
        for (int i = 0; i < arguments.Length; i++)
        {
            var argument = new ArgumentSyntax(arguments[i]);
            FieldSymbol field = made.Fields[i];
            RejectFieldMarker(argument);
            int beforeLabel = _diagnostics.Count;
            orderReported |= CheckFieldLabel(made, field, argument.Label, argument.Value, orderReported);
            AgniType? wanted = Substitute(field.Type, bindings, parameters, out _);
            AgniType actual = CheckValue(argument.Value, wanted);
            if (orderReported || _diagnostics.Count != beforeLabel || actual.IsError)
            {
                broken = true;
                continue;
            }

            Unify(field.Type, actual, bindings, parameters);
            given.Add((argument.Value, field, actual));
        }

        if (broken || _diagnostics.Count != before)
        {
            return AgniType.Error;
        }

        foreach ((SyntaxNode value, FieldSymbol field, AgniType actual) in given)
        {
            AgniType? wanted = Substitute(field.Type, bindings, parameters, out _);
            if (wanted is not null && !ExpectType(wanted, actual, value, $"Field '{field.Name}' of '{made.Name}' is {wanted}"))
            {
                return AgniType.Error;
            }
        }

        if (parameters.Any(parameter => !bindings.ContainsKey(parameter)))
        {
            ReportDataArguments(callee, made.Owner, made.Name);
            return AgniType.Error;
        }

        foreach (AgniType parameter in parameters)
        {
            if (!CheckLimitArgument(parameter, bindings[parameter], callee.Span))
            {
                return AgniType.Error;
            }
        }

        AgniType type = made.Owner.Apply([.. parameters.Select(parameter => bindings[parameter])]);
        _symbols[call] = _symbols[callee] = type.Data!.Cases[made.Index];
        return type;
    }
}
