using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static Dictionary<(string Record, string Interface, string Member), string> InterfaceImplementations(CheckedFile file) =>
        file.DataTypes.SelectMany(record => record.Conformances.SelectMany(conformance => conformance.Members))
            .ToDictionary(match => (match.Implementation.Owner.Name, match.Interface.Name, match.Member.Name),
                match => match.Implementation.QualifiedName);

    private static IEnumerable<CoreFunction> InterfacePromiseHelpers(CheckedFile file, LiftedFunctions lifted)
    {
        foreach (InterfaceSymbol iface in file.Interfaces)
        {
            foreach (FunctionSymbol member in iface.Members)
            {
                int requires = 0;
                int ensures = 0;
                foreach (PromiseSyntax promise in FunctionLowerer.PromisesOf(member))
                {
                    string helper = FunctionLowerer.HelperName(iface.Name + "." + member.Name, !promise.IsRequires,
                        promise.IsRequires ? ++requires : ++ensures);
                    yield return new FunctionLowerer(file, lifted).LowerPromiseHelper(member, null, helper, promise);
                }
            }
        }
    }
}

internal sealed partial class FunctionLowerer
{
    private CoreExpression LowerInterfaceCall(SyntaxNode call, FunctionSymbol member, InterfaceSymbol iface, List<CoreStatement> into)
    {
        var syntax = new CallSyntax(call);
        SyntaxNode target = new FieldAccessSyntax(syntax.Callee).Target;
        var writeBacks = new List<WriteBack>();
        var parts = new List<Lowered>
        {
            member.ChangesOwner ? LowerChangedPlace(target, writeBacks) : LowerPart(target),
        };
        int index = 0;
        foreach (ArgumentSyntax argument in syntax.Arguments)
        {
            parts.Add(LowerArgument(argument, member, index++, writeBacks));
        }

        List<CoreExpression> values = Combine(parts, into);
        if (InterfaceRequirements(member, iface) is { } group)
        {
            values = CheckRequires(values, call.Span, into, [group]);
        }

        return FinishCall(new CoreInterfaceCall(values[0], iface.Name, member.Name, values.GetRange(1, values.Count - 1),
            TypeOf(call), call.Span), writeBacks, into);
    }

    private static RequiresGroup? InterfaceRequirements(FunctionSymbol member, InterfaceSymbol iface)
    {
        PromiseSyntax[] lines = [.. PromisesOf(member).Where(p => p.IsRequires)];
        return lines.Length == 0 ? null : new RequiresGroup(iface.Name + "." + member.Name, lines, SkipReceiver: true, []);
    }

    private List<CoreExpression> CheckInheritedRequires(FunctionSymbol function, List<CoreExpression> arguments, TextSpan span, List<CoreStatement> into)
    {
        RequiresGroup[] groups = [.. function.InheritedPromises
            .DistinctBy(line => line.Member)
            .Select(line => InterfaceRequirements(line.Member, line.Interface))
            .OfType<RequiresGroup>()];
        return groups.Length == 0 ? arguments : CheckRequires(arguments, span, into, groups);
    }

    private static IEnumerable<SyntaxNode> OldNodes(PromiseSyntax promise) =>
        promise.Condition!.DescendantNodesAndSelf().Where(node => node.Kind == SyntaxKind.OldExpression);

    private void AddInheritedEnsures(FunctionSymbol function, List<CoreLocal> parameters, List<CoreStatement> prologue)
    {
        foreach (var group in function.InheritedPromises.GroupBy(line => line.Member))
        {
            FunctionSymbol member = group.Key;
            for (int i = 0; i < member.Parameters.Count; i++)
            {
                _bySymbol[member.Parameters[i]] = parameters[i + 1];
            }

            int number = 0;
            foreach (InheritedPromise inherited in group)
            {
                var promise = new PromiseSyntax(inherited.Line);
                if (promise.IsRequires)
                {
                    continue;
                }

                var oldValues = new List<CoreLocal>();
                foreach (SyntaxNode old in OldNodes(promise))
                {
                    CoreExpression value = LowerValue(Expression(old), prologue);
                    CoreLocal kept = Temporary(value.Type, old.Span);
                    prologue.Add(Set(kept, value, old.Span));
                    oldValues.Add(kept);
                }

                string helper = HelperName(inherited.Interface.Name + "." + member.Name, ensures: true, ++number);
                string text = PromiseText(_file, promise) + " (from " + inherited.Interface.Name + ")";
                _ensuresLines.Add(new EnsuresLine(helper, text, promise.Keyword.Span, oldValues));
            }
        }
    }
}
