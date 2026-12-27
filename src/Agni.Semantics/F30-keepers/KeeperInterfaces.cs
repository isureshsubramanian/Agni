using Agni.Diagnostics;

namespace Agni.Semantics;

internal enum VisitUseKind
{
    InsideVisit,
    InlineFunction,
    FunctionValue,
}

internal sealed record VisitUse(TextSpan Span, FunctionSymbol Function, VisitUseKind Kind, string? Region);

internal static class KeeperInterfaces
{
    internal static string NestedMessage(FunctionSymbol function, string reason, string? region) => ReferenceEquals(function, BuiltIns.SequenceRead)
        ? $"Reading a sequence here {reason}, and this is inside the visit of {region}; a visit cannot contain another visit. Collect the sequence with '.to_list()' before the 'with' block."
        : $"'{function.Name}' {reason}, and this call is inside the visit of {region}; a visit cannot contain another visit. Call it before or after the 'with' block.";

    internal static string InlineMessage(FunctionSymbol function, string reason) => ReferenceEquals(function, BuiltIns.SequenceRead)
        ? $"An inline function value cannot read a sequence here, because that {reason}: the inline function can be called from anywhere, even inside another visit. Read it in a named function instead."
        : $"An inline function value cannot call '{function.Name}', which {reason}: the inline function can be called from anywhere, even inside another visit. Call '{function.Name}' directly instead.";

    internal static string ValueMessage(FunctionSymbol function, string reason) =>
        $"'{function.Name}' {reason}, so it cannot be passed as a value: a function value can be called from anywhere, even inside another visit. Call '{function.Name}' directly instead.";

    internal static IEnumerable<MemberFunction> Providers(IEnumerable<DataTypeSymbol> types, FunctionSymbol member) =>
        types.Where(static type => !type.IsKeeper).SelectMany(static type => type.Conformances).SelectMany(static conformance => conformance.Members)
            .Where(provided => ReferenceEquals(provided.Member, member)).Select(static provided => provided.Implementation);

    private static bool MayCallInterface(AgniType type) => CollectionTypes.ContainsInterface(type) || CollectionTypes.ContainsTypeParameter(type);

    private static IEnumerable<AgniType> HandedOut(FunctionSymbol function) =>
        function.Parameters.Where(static parameter => parameter.Marker == ParameterMarker.Mut || parameter.Type.Data is { IsKeeper: true })
            .Select(static parameter => parameter.Type).Append(function.ReturnType);

    internal static void Check(IReadOnlyCollection<CheckedFile> files, CancellationToken cancellationToken)
    {
        var reasons = new Dictionary<FunctionSymbol, string>(ReferenceEqualityComparer.Instance);
        var callers = new Dictionary<FunctionSymbol, List<(FunctionSymbol Caller, MemberFunction? Provider)>>(ReferenceEqualityComparer.Instance);
        var pending = new Queue<FunctionSymbol>();
        void AddCaller(FunctionSymbol callee, FunctionSymbol caller, MemberFunction? provider)
        {
            if (!callers.TryGetValue(callee, out List<(FunctionSymbol, MemberFunction?)>? known))
            {
                known = [];
                callers.Add(callee, known);
            }

            known.Add((caller, provider));
        }

        FunctionSymbol[] packageMembers = [.. files.Where(static file => file.PackageContract is not null)
            .SelectMany(static file => file.Interfaces).SelectMany(static declared => declared.Members)];
        foreach (CheckedFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (FunctionSymbol function in file.Functions.Concat(file.DataTypes.SelectMany(static type => type.Members).Select(static member => member.Function))
                .Where(static function => function.Declaration is not null && function.ReturnType.Kind == TypeKind.Seq))
            {
                AddCaller(function, BuiltIns.SequenceRead, null);
            }

            if (file.PackageContract is not null)
            {
                foreach (FunctionSymbol function in file.Functions.Where(static function => function.Parameters.Any(static parameter => MayCallInterface(parameter.Type)))
                    .Concat(file.DataTypes.SelectMany(static type => type.Members)
                        .Where(static member => MayCallInterface(member.Owner.Type) || member.Function.Parameters.Any(static parameter => MayCallInterface(parameter.Type)))
                        .Select(static member => member.Function)))
                {
                    FunctionSymbol[] handedOut = [.. HandedOut(function).SelectMany(CollectionTypes.InterfacesIn).SelectMany(static declared => declared.Members).Distinct()];
                    foreach (FunctionSymbol member in packageMembers)
                    {
                        AddCaller(member, function, null);
                        foreach (FunctionSymbol hidden in handedOut.Where(hidden => !ReferenceEquals(hidden, member)))
                        {
                            AddCaller(member, hidden, null);
                        }
                    }
                }
            }

            foreach ((FunctionSymbol function, string reason) in file.Visits)
            {
                if (reasons.TryAdd(function, reason))
                {
                    pending.Enqueue(function);
                }
            }

            foreach ((FunctionSymbol caller, IReadOnlyList<FunctionSymbol> callees) in file.VisitCalls)
            {
                foreach (FunctionSymbol callee in callees)
                {
                    AddCaller(callee, caller, null);
                }
            }

            foreach (ProvidedMember provided in file.DataTypes.Where(static type => !type.IsKeeper)
                .SelectMany(static type => type.Conformances).SelectMany(static conformance => conformance.Members))
            {
                AddCaller(provided.Implementation.Function, provided.Member, provided.Implementation);
            }
        }

        while (pending.TryDequeue(out FunctionSymbol? function))
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach ((FunctionSymbol caller, MemberFunction? provider) in callers.GetValueOrDefault(function) ?? [])
            {
                string reason = ReferenceEquals(caller, BuiltIns.SequenceRead) ? $"can run '{function.Name}', which {reasons[function]}"
                    : ReferenceEquals(function, BuiltIns.SequenceRead) ? $"reads a sequence, which {reasons[function]}"
                    : provider is null ? $"calls '{function.Name}', which {reasons[function]}"
                    : $"is called through the interface '{caller.InterfaceOwner?.Name}', and '{provider.QualifiedName}' {reasons[function]}";
                if (reasons.TryAdd(caller, reason))
                {
                    pending.Enqueue(caller);
                }
            }
        }

        foreach (CheckedFile file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reported = new HashSet<(int, string)>(file.Diagnostics.Select(static d => (d.Location.Span.Start, d.Code)));
            var found = new List<Diagnostic>();
            foreach (VisitUse use in file.VisitUses)
            {
                if (!reasons.TryGetValue(use.Function, out string? reason))
                {
                    continue;
                }

                DiagnosticCodeInfo code = use.Kind == VisitUseKind.InsideVisit ? DiagnosticCodes.NestedVisit : DiagnosticCodes.VisitInFunctionValue;
                if (reported.Add((use.Span.Start, code.Code)))
                {
                    found.Add(new Diagnostic(code.Code, Severity.Error, use.Kind switch
                    {
                        VisitUseKind.InsideVisit => NestedMessage(use.Function, reason, use.Region),
                        VisitUseKind.InlineFunction => InlineMessage(use.Function, reason),
                        _ => ValueMessage(use.Function, reason),
                    }, new SourceLocation(file.Tree.File, use.Span)));
                }
            }

            if (found.Count > 0)
            {
                file.Diagnostics = [.. file.Diagnostics, .. found];
            }
        }
    }
}
