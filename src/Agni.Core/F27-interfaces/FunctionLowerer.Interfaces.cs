using System.Globalization;
using Agni.Diagnostics;
using Agni.Semantics;
using Agni.Syntax;

namespace Agni.Core;

public static partial class CoreLowering
{
    private static Dictionary<(string Interface, string Member), IReadOnlyList<CorePromise>> InterfaceContracts(
        IEnumerable<CheckedFile> files, CoreNames names) =>
        files.SelectMany(file => file.Interfaces.SelectMany(iface => iface.Members.Select(member => (file, iface, member))))
            .ToDictionary(item => (names.Interface(item.iface), item.member.Name),
                item => FunctionLowerer.DescribeInterface(item.file, item.iface, item.member, names));

    private static Dictionary<string, IReadOnlySet<string>> InterfaceProviders(IEnumerable<CheckedFile> files, CoreNames names) =>
        files.SelectMany(file => file.DataTypes.SelectMany(data => data.Conformances.Select(c => (data, c.Interface))))
            .GroupBy(item => names.Interface(item.Interface), StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<string>)group.Select(item => names.Data(item.data))
                .ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);

    private static Dictionary<(string Record, string Interface, string Member), string> InterfaceImplementations(CheckedFile file, CoreNames names) =>
        file.DataTypes.SelectMany(record => record.Conformances.SelectMany(conformance => conformance.Members))
            .ToDictionary(match => (names.Data(match.Implementation.Owner), names.Interface(match.Interface), match.Member.Name),
                match => names.Member(match.Implementation));

    private static Dictionary<string, string[]> ProvidedInterfaces(CheckedFile file, CoreNames names) =>
        file.DataTypes.Where(record => record.Conformances.Count > 0).ToDictionary(names.Data,
            record => record.Conformances.Select(conformance => names.Interface(conformance.Interface)).ToArray(), StringComparer.Ordinal);

    private static IReadOnlyList<CoreInterface> DescribeInterfaces(CheckedFile file, CoreNames names) =>
        [.. file.Interfaces.Select(iface => new CoreInterface(names.Interface(iface), iface.IsPublic,
            [.. iface.Members.Select(member => new CoreInterfaceMember(member.Name, names.TypeOf(member.ReturnType),
                [.. member.Parameters.Select((p, i) => new CoreLocal(i, p.Name, names.TypeOf(p.Type),
                    FunctionLowerer.KindOf(p), p.NameSpan))]))]))];

    private static IEnumerable<CoreFunction> InterfaceRangeValidators(CheckedFile file, LiftedFunctions lifted) =>
        file.DataTypes.Where(record => record.Conformances.Count > 0 && EntryChecks.HoldsRange(record.Type))
            .Select(record => new FunctionLowerer(file, lifted).LowerInterfaceRangeValidator(record));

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
                    string helper = FunctionLowerer.HelperName(lifted.Names.Interface(iface) + "." + member.Name, !promise.IsRequires,
                        promise.IsRequires ? ++requires : ++ensures);
                    yield return new FunctionLowerer(file, lifted).LowerPromiseHelper(member, null, helper, promise);
                    int entry = 0;
                    foreach (SyntaxNode old in FunctionLowerer.OldNodes(promise))
                    {
                        yield return new FunctionLowerer(file, lifted).LowerPromiseHelper(member, null,
                            FunctionLowerer.EntryValueName(helper, ++entry), promise, old);
                    }
                }
            }
        }
    }
}

internal sealed partial class FunctionLowerer
{
    internal CoreFunction LowerInterfaceRangeValidator(DataTypeSymbol record)
    {
        TextSpan span = record.NameSpan;
        var receiver = new CoreLocal(0, "$self", Names.TypeOf(record.Type), CoreLocalKind.Parameter, span);
        _locals.Add(receiver);
        List<CoreStatement> body = EntryFor([(record.Type, receiver, span)]);
        return new CoreFunction(CoreDataNames.InterfaceRangeValidator(Names.Data(record)), CoreFunctionKind.Function, false,
            [receiver], CoreType.Nothing, [.. _locals], body, span, span)
        {
            TypeParameters = [.. record.TypeParameters.Select(Names.TypeOf)],
        };
    }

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

        var made = new CoreInterfaceCall(values[0], Names.Interface(iface), member.Name, values.GetRange(1, values.Count - 1), TypeOf(call), call.Span);
        return FinishCall(made, writeBacks, into);
    }

    private RequiresGroup? InterfaceRequirements(FunctionSymbol member, InterfaceSymbol iface)
    {
        PromiseSyntax[] lines = [.. PromisesOf(member).Where(p => p.IsRequires)];
        return lines.Length == 0 ? null : new RequiresGroup(Names.Interface(iface) + "." + member.Name, lines, SkipReceiver: true, [], Names.FileOf(iface) ?? _file);
    }

    private List<CoreExpression> CheckInheritedRequires(FunctionSymbol function, List<CoreExpression> arguments, TextSpan span, List<CoreStatement> into)
    {
        RequiresGroup[] groups = [.. function.InheritedPromises
            .Where(line => line.Interface is not null)
            .DistinctBy(line => line.Member)
            .Select(line => InterfaceRequirements(line.Member, line.Interface!))
            .OfType<RequiresGroup>()];
        return groups.Length == 0 ? arguments : CheckRequires(arguments, span, into, groups);
    }

    internal static string EntryValueName(string helper, int index) =>
        helper + "$entry$" + index.ToString(CultureInfo.InvariantCulture);

    internal static IReadOnlyList<CorePromise> DescribeInterface(CheckedFile file, InterfaceSymbol iface, FunctionSymbol member, CoreNames names)
    {
        string owner = names.Interface(iface) + "." + member.Name;
        return [.. Describe(file, member, owner, names).Zip(PromisesOf(member), (line, syntax) => line with
        {
            EntryValues = [.. OldNodes(syntax).Select((_, i) => EntryValueName(line.Helper, i + 1))],
        })];
    }

    private IReadOnlyList<CorePromise> DescribeInherited(FunctionSymbol function) =>
        [.. function.InheritedPromises.Where(line => line.Interface is not null).DistinctBy(line => line.Member).SelectMany(line =>
            DescribeInterface(Names.FileOf(line.Interface!) ?? _file, line.Interface!, line.Member, Names).Select(promise => promise with
            {
                Text = promise.Text + " (from " + line.Interface!.Name + ")",
                Span = DeclaredElsewhere(line.Interface!) is null ? promise.Span : function.NameSpan,
            }))];

    private CheckedFile? DeclaredElsewhere(InterfaceSymbol iface) =>
        Names.FileOf(iface) is { } file && !ReferenceEquals(file, _file) ? file : null;

    private CoreExpression LowerOldFrom(CheckedFile source, SyntaxNode old, TextSpan place, List<CoreStatement> prologue)
    {
        CheckedFile own = _file;
        var lowered = new List<CoreStatement>();
        CoreExpression value;
        try
        {
            _file = source;
            value = LowerValue(Expression(old), lowered);
        }
        finally
        {
            _file = own;
        }

        var moved = new ModulePositions(0, place);
        prologue.AddRange(moved.Statements(lowered));
        return moved.Expression(value);
    }

    internal static IEnumerable<SyntaxNode> OldNodes(PromiseSyntax promise) =>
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

                CheckedFile? elsewhere = DeclaredElsewhere(inherited.Interface!);
                TextSpan? place = elsewhere is null ? null : function.NameSpan;
                var oldValues = new List<CoreLocal>();
                foreach (SyntaxNode old in OldNodes(promise))
                {
                    TextSpan at = place ?? old.Span;
                    CoreExpression value = elsewhere is null ? LowerValue(Expression(old), prologue) : LowerOldFrom(elsewhere, old, at, prologue);
                    CoreLocal kept = Temporary(value.Type, at);
                    prologue.Add(Set(kept, value, at));
                    oldValues.Add(kept);
                }

                string helper = HelperName(Names.Interface(inherited.Interface!) + "." + member.Name, ensures: true, ++number);
                string text = PromiseText(Names.FileOf(inherited.Interface!) ?? _file, promise) + " (from " + inherited.Interface!.Name + ")";
                _ensuresLines.Add(new EnsuresLine(helper, text, place ?? promise.Keyword.Span, oldValues));
            }
        }
    }
}
