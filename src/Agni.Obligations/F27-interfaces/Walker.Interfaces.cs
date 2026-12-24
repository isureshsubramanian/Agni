using Agni.Core;
using Agni.Prover;

namespace Agni.Obligations;

internal sealed partial class Walker
{
    private void AssumeInheritedRequirements(List<Sym> arguments, PathState path)
    {
        if (!function.InheritedPromises.Any(static line => line.Kind == CorePromiseKind.Requires))
        {
            return;
        }

        List<Sym> inputs = [.. arguments.Skip(1)];
        var contracts = program.InterfaceImplementations.Where(pair => pair.Value == function.Name)
            .Select(pair => program.InterfaceContracts.GetValueOrDefault((pair.Key.Interface, pair.Key.Member)))
            .OfType<IReadOnlyList<CorePromise>>().ToList();
        var allowed = new List<Formula>();
        foreach (var contract in contracts)
        {
            PathState entry = contracts.Count == 1 ? path : path.Copy();
            allowed.Add(Formula.AllOf(contract.Where(static line => line.Kind == CorePromiseKind.Requires)
                .Select(line => Inline(line.Helper, inputs, entry))));
        }

        if (allowed.Count > 0)
        {
            path.Assume(allowed.Aggregate(Formula.False, Formula.Either));
        }
    }

    private Formula InheritedRequirements(CoreFunction callee, List<Sym> arguments, PathState path)
    {
        CorePromise[] lines = [.. callee.InheritedPromises.Where(static line => line.Kind == CorePromiseKind.Requires)];
        if (lines.Length == 0)
        {
            return Formula.True;
        }

        List<Sym> inputs = [.. arguments.Skip(1)];
        PromiseSite? outer = checking;
        checking = null;
        try
        {
            return Formula.AllOf([.. lines.Select(line => Inline(line.Helper, inputs, path))]);
        }
        finally
        {
            checking = outer;
        }
    }

    private Sym InterfaceCall(CoreInterfaceCall call, Dictionary<int, Sym>? scope, PathState path, bool promise)
    {
        var arguments = new List<CoreExpression> { call.Target };
        arguments.AddRange(call.Arguments);
        var before = arguments.Select(a => Eval(a, scope, path, promise)).ToList();
        Sym result = Fresh(call.Type, call.Member + "_result", path, 0);
        CoreInterfaceMember member = program.Interfaces.First(i => string.Equals(i.Name, call.Interface, StringComparison.Ordinal))
            .Members.First(m => string.Equals(m.Name, call.Member, StringComparison.Ordinal));
        List<Sym> after = [.. AfterCall([call.Target], before.GetRange(0, 1), scope, path, []),
            .. AfterCall(call.Arguments, before.GetRange(1, before.Count - 1), scope, path, member.Parameters)];

        CutInterfaceCircle(call);
        if (program.InterfaceContracts.TryGetValue((call.Interface, call.Member), out var contract))
        {
            AssumeInterfaceEnsures(contract, before, after, result, path, promise);
        }

        return result;
    }

    private void CutInterfaceCircle(CoreExpression call)
    {
        if (Mode.Bound > 0 && CoreWalk.ThroughInterfaces(program, call).Any(facts.InInterfaceCircle))
        {
            Mode.Tally.RecursionCut = true;
        }
    }

    private void AssumeInterfaceEnsures(IReadOnlyList<CorePromise> contract, List<Sym> before, List<Sym> after,
        Sym result, PathState path, bool promise, CoreFunction? known = null, Formula? fits = null)
    {
        if (!program.AllowInterfaceEnsures || Proving(path) || (measuring is not null && known is null)
            || ((promise || measuring is not null) && contract.Any(static line => line.Kind == CorePromiseKind.Requires)))
        {
            return;
        }

        List<Sym> entry = before.GetRange(1, before.Count - 1);
        List<Sym> given = after.GetRange(1, after.Count - 1);
        if (result is not NothingSym)
        {
            given.Add(result);
        }

        PromiseSite? outer = checking;
        checking = null;
        try
        {
            foreach (CorePromise ensures in contract.Where(static line => line.Kind == CorePromiseKind.Ensures))
            {
                List<Sym> inputs = [.. given];
                foreach (string helper in ensures.EntryValues)
                {
                    if (InlineValue(helper, entry, path) is { } value)
                    {
                        inputs.Add(value);
                    }
                    else
                    {
                        break;
                    }
                }

                if (inputs.Count == given.Count + ensures.EntryValues.Count)
                {
                    Formula holds = Inline(ensures.Helper, inputs, path);
                    path.Assume(measuring is null || fits is null ? holds : Formula.IfThen(fits, holds));
                    if (measuring is not null && known is not null)
                    {
                        Trust(known, path);
                    }
                }
            }
        }
        finally
        {
            checking = outer;
        }
    }

    private List<Sym> AfterCall(IReadOnlyList<CoreExpression> arguments, List<Sym> before,
        Dictionary<int, Sym>? scope, PathState path, IReadOnlyList<CoreLocal> parameters)
    {
        List<Sym> after = [.. before];
        for (int i = 0; i < arguments.Count; i++)
        {
            if (arguments[i] is CoreRef reference)
            {
                Sym changed = Fresh(reference.Local.Type, reference.Local.Name, path, 0);
                after[i] = changed;
                if (scope is null)
                {
                    path.Locals = path.Locals.SetItem(reference.Local.Index, changed);
                }
                else
                {
                    scope[reference.Local.Index] = changed;
                }
            }
            else if (i < parameters.Count && parameters[i].IsChangeable)
            {
                after[i] = Fresh(parameters[i].Type, parameters[i].Name, path, 0);
            }
        }

        return after;
    }
}
