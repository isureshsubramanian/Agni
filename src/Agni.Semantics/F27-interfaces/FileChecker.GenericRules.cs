using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal enum GenericTypeRule
{
    PrintForeignObject,
    PrintSequence,
    PrintKeeper,
    PrintFunction,
    ReplaceKeeper,
    ParallelCapture,
    ParallelStruct,
    ShowUnwrapError,
    InlineCapture,
}

internal sealed record GenericTypeRequirement(AgniType Parameter, GenericTypeRule Rule, string Function, SourceLocation Origin, InterfaceSymbol? Provider = null);

internal sealed partial class FileChecker
{
    private static readonly GenericTypeRule[] PrintRules =
        [GenericTypeRule.PrintForeignObject, GenericTypeRule.PrintSequence, GenericTypeRule.PrintKeeper, GenericTypeRule.PrintFunction];

    private readonly Dictionary<SyntaxNode, HashSet<GenericTypeRequirement>> _genericRules = new(ReferenceEqualityComparer.Instance);
    private readonly List<GenericRuleUse> _genericRuleUses = [];
    private readonly HashSet<SyntaxNode> _interfaceConversions =
        new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<(InterfaceSymbol Interface, AgniType Type)> _parallelProviders = [];
    private readonly HashSet<(TextSpan Span, AgniType Type, bool Inline)> _parallelInterfaceUses = [];

    private sealed class RequirementComparer : IEqualityComparer<GenericTypeRequirement>
    {
        public bool Equals(GenericTypeRequirement? x, GenericTypeRequirement? y) =>
            x == y || x is not null && y is not null && x.Parameter == y.Parameter && x.Rule == y.Rule && x.Provider == y.Provider;

        public int GetHashCode(GenericTypeRequirement obj) => HashCode.Combine(obj.Parameter, obj.Rule, obj.Provider);
    }


    private sealed record GenericRuleUse(
        SyntaxNode? Caller, FunctionSymbol Function, TextSpan Span,
        IReadOnlyList<AgniType> Parameters, IReadOnlyList<AgniType> Arguments, object Site, int? BoundArgument = null);

    private void RecordGenericUse(FunctionSymbol function, TextSpan span, IReadOnlyList<AgniType> parameters, IReadOnlyList<AgniType> arguments)
    {
        if (function.Declaration is null || parameters.Count == 0)
        {
            return;
        }

        var site = new object();
        _genericRuleUses.Add(new(_body?.RuleDeclaration, function, span, parameters, arguments, site));
        RecordProviderLimits(span, parameters, arguments, site);
    }

    private void RecordProviderLimits(TextSpan span, IReadOnlyList<AgniType> parameters, IReadOnlyList<AgniType> arguments, object site)
    {
        for (int i = 0; i < parameters.Count; i++)
        {
            if (parameters[i].Limit?.Interface is { } iface)
            {
                RecordProviderUse(arguments[i], iface, span, site, i);
            }
        }
    }

    private void RecordProviderUse(AgniType type, InterfaceSymbol iface, TextSpan span, object site, int? boundArgument = null)
    {
        if (type.Data is not { } data || data.Definition.TypeParameters.Count == 0
            || data.Conformances.FirstOrDefault(c => c.Interface == iface) is not { } conformance)
        {
            return;
        }

        foreach (ProvidedMember member in conformance.Members)
        {
            _genericRuleUses.Add(new(_body?.RuleDeclaration, member.Implementation.Function, span,
                data.Definition.TypeParameters, data == data.Definition ? data.TypeParameters : data.TypeArguments, site, boundArgument));
        }
    }

    private void RecordInterfaceConversion(SyntaxNode value, AgniType type, InterfaceSymbol iface)
    {
        if (!_interfaceConversions.Add(TreeReader.Unwrap(value)))
        {
            return;
        }

        RecordProviderUse(type, iface, value.Span, new object());
        _parallelProviders.Add((iface, type));
        RecordGenericRule(value, type, GenericTypeRule.ParallelCapture, iface);
    }

    private void RecordParallelInterfaceUse(SyntaxNode expression, AgniType type, bool inline = false)
    {
        if (CollectionTypes.ContainsInterface(type))
        {
            _parallelInterfaceUses.Add((expression.Span, type, inline));
        }
    }

    private void RecordPrintRules(SyntaxNode expression, AgniType type)
    {
        foreach (GenericTypeRule rule in PrintRules)
        {
            RecordGenericRule(expression, type, rule);
        }
    }

    private void RecordGenericRule(SyntaxNode expression, AgniType type, GenericTypeRule rule, InterfaceSymbol? provider = null)
    {
        if (_body is not { TypeParameters.Count: > 0 } body)
        {
            return;
        }

        foreach (AgniType parameter in RuleParameters(type, rule))
        {
            AddGenericRule(body.RuleDeclaration, new(parameter, rule, body.RuleFunction, Location(expression.Span), provider));
        }
    }

    private bool AddGenericRule(SyntaxNode declaration, GenericTypeRequirement requirement)
    {
        if (!_genericRules.TryGetValue(declaration, out HashSet<GenericTypeRequirement>? requirements))
        {
            requirements = new HashSet<GenericTypeRequirement>(new RequirementComparer());
            _genericRules.Add(declaration, requirements);
        }

        return requirements.Add(requirement);
    }

    private static HashSet<AgniType> RuleParameters(AgniType type, GenericTypeRule rule)
    {
        var parameters = new HashSet<AgniType>(ReferenceEqualityComparer.Instance);
        FindRulePart(type, rule, part =>
        {
            if (part.Kind == TypeKind.TypeParameter)
            {
                parameters.Add(part);
            }

            return false;
        });
        return parameters;
    }

    private static bool FindRulePart(AgniType type, GenericTypeRule rule, Func<AgniType, bool> matches) =>
        rule == GenericTypeRule.ReplaceKeeper ? matches(type) :
        CollectionTypes.Find(type, matches, new HashSet<AgniType>(ReferenceEqualityComparer.Instance),
            includeSequenceItems: rule is GenericTypeRule.PrintForeignObject or GenericTypeRule.ParallelCapture or GenericTypeRule.ParallelStruct or GenericTypeRule.InlineCapture) is not null;

    private static bool ViolatesRule(AgniType type, GenericTypeRule rule) => rule switch
    {
        GenericTypeRule.PrintForeignObject => CollectionTypes.ContainsForeignObject(type),
        GenericTypeRule.ParallelCapture or GenericTypeRule.InlineCapture => CollectionTypes.CannotShareWithTasks(type),
        GenericTypeRule.PrintSequence => CollectionTypes.ContainsSequence(type),
        GenericTypeRule.PrintKeeper => ContainsKeeper(type),
        GenericTypeRule.PrintFunction => CollectionTypes.CannotPrint(type),
        GenericTypeRule.ReplaceKeeper => type.Data is { IsKeeper: true },
        GenericTypeRule.ParallelStruct => CollectionTypes.ContainsForeignStruct(type),
        GenericTypeRule.ShowUnwrapError => CannotShowUnwrapError(type),
        _ => false,
    };

    private static DiagnosticCodeInfo RuleCode(GenericTypeRule rule) => rule switch
    {
        GenericTypeRule.PrintForeignObject => DiagnosticCodes.ForeignObjectPrinted,
        GenericTypeRule.PrintSequence => DiagnosticCodes.SequencePrinting,
        GenericTypeRule.PrintKeeper => DiagnosticCodes.KeeperComparedOrPrinted,
        GenericTypeRule.PrintFunction => DiagnosticCodes.NotYetSupported,
        GenericTypeRule.ReplaceKeeper => DiagnosticCodes.KeeperAssignedWhole,
        GenericTypeRule.ShowUnwrapError => DiagnosticCodes.TypeMismatch,
        GenericTypeRule.InlineCapture => DiagnosticCodes.ForeignObjectInClosure,
        _ => DiagnosticCodes.ForeignObjectInParallel,
    };

    private static string RuleAction(GenericTypeRule rule) => rule switch
    {
        GenericTypeRule.PrintForeignObject => "print an opaque .NET object",
        GenericTypeRule.PrintSequence => "print a sequence",
        GenericTypeRule.PrintKeeper => "print a keeper",
        GenericTypeRule.PrintFunction => "print a function value",
        GenericTypeRule.ReplaceKeeper => "replace a keeper as a whole",
        GenericTypeRule.ShowUnwrapError => "unwrap a Result whose error has no text form",
        GenericTypeRule.InlineCapture => "keep a .NET object or a sequence in an inline function",
        _ => "share an opaque .NET value or a sequence with parallel work",
    };

    private static string RuleAdvice(GenericTypeRule rule) => rule switch
    {
        GenericTypeRule.PrintForeignObject or GenericTypeRule.PrintFunction => "Print a plain value instead.",
        GenericTypeRule.PrintSequence => "Collect the sequence into a list before printing it.",
        GenericTypeRule.PrintKeeper => "Read a plain value from the keeper with 'with' and print that.",
        GenericTypeRule.ReplaceKeeper => "Change the keeper's fields inside 'with'.",
        GenericTypeRule.ShowUnwrapError => "'.unwrap()' must be able to show the error when it stops. Use 'match' to handle the error instead.",
        GenericTypeRule.InlineCapture => ParallelInterfaces.InlineAdvice,
        _ => ParallelInterfaces.Advice,
    };

    private void PropagateGenericRules(ILookup<SyntaxNode, GenericRuleUse> callers,
        IReadOnlyDictionary<SyntaxNode, HashSet<GenericTypeRequirement>> imported)
    {
        var pending = new Queue<(SyntaxNode Declaration, GenericTypeRequirement Requirement)>(
            _genericRules.Concat(imported).SelectMany(entry => entry.Value.Select(rule => (entry.Key, rule))));
        while (pending.TryDequeue(out var item))
        {
            _cancellationToken.ThrowIfCancellationRequested();
            foreach (GenericRuleUse use in callers[item.Declaration])
            {
                int index = ParameterIndex(use, item.Requirement.Parameter);
                if (use.Caller is not { } caller || index < 0)
                {
                    continue;
                }

                foreach (AgniType parameter in RuleParameters(use.Arguments[index], item.Requirement.Rule))
                {
                    GenericTypeRequirement forwarded = item.Requirement with { Parameter = parameter };
                    if (AddGenericRule(caller, forwarded))
                    {
                        pending.Enqueue((caller, forwarded));
                    }
                }
            }
        }
    }

    private void CheckGenericTypeRules()
    {
        var callers = _genericRuleUses.ToLookup(use => use.Function.Declaration!);
        var imported = new Dictionary<SyntaxNode, HashSet<GenericTypeRequirement>>(ReferenceEqualityComparer.Instance);
        foreach (var group in callers)
        {
            if (_fileScope.Modules?.FileOf(group.First().Function)?.GenericTypeRequirements.GetValueOrDefault(group.Key) is { } requirements)
            {
                imported.Add(group.Key, requirements);
            }
        }

        PropagateGenericRules(callers, imported);
        var reported = new HashSet<(object Site, int Index)>();
        foreach (GenericRuleUse use in _genericRuleUses)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SyntaxNode declaration = use.Function.Declaration!;
            if ((imported.GetValueOrDefault(declaration) ?? _genericRules.GetValueOrDefault(declaration)) is not { } requirements)
            {
                continue;
            }

            foreach (GenericTypeRequirement requirement in requirements.OrderBy(r => r.Rule))
            {
                int index = ParameterIndex(use, requirement.Parameter);
                if (index < 0)
                {
                    continue;
                }

                AgniType type = use.Arguments[index];
                if (requirement.Provider is { } provider)
                {
                    _parallelProviders.Add((provider, type));
                    continue;
                }

                if (!ViolatesRule(type, requirement.Rule))
                {
                    if (requirement.Rule is GenericTypeRule.ParallelCapture or GenericTypeRule.InlineCapture && CollectionTypes.ContainsInterface(type))
                    {
                        _parallelInterfaceUses.Add((use.Span, type, requirement.Rule == GenericTypeRule.InlineCapture));
                    }

                    continue;
                }

                if (!reported.Add((use.Site, use.BoundArgument ?? index)))
                {
                    continue;
                }

                SourceLocation origin = requirement.Origin;
                int line = origin.File.GetLine(origin.Span.Start);
                Report(RuleCode(requirement.Rule), use.Span,
                    $"Using '{use.Function.Name}' with '{type}' would {RuleAction(requirement.Rule)} in '{requirement.Function}' on line {line}. {RuleAdvice(requirement.Rule)}",
                    [new RelatedLocation(origin, "the operation that needs this rule")]);
            }
        }
    }

    private static int ParameterIndex(GenericRuleUse use, AgniType parameter)
    {
        for (int i = 0; i < use.Parameters.Count; i++)
        {
            if (use.Parameters[i] == parameter)
            {
                return i;
            }
        }

        return -1;
    }
}
