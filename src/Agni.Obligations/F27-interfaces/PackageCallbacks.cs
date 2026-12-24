using System.Runtime.CompilerServices;
using Agni.Core;

namespace Agni.Obligations;

public sealed class PackageCallbacks
{
    private static readonly ConditionalWeakTable<CoreProgram, PackageCallbacks> Known = [];

    private readonly CoreProgram program;

    private readonly Dictionary<string, CoreFunction> packageFunctions;

    private readonly Dictionary<string, CoreInterface> interfaces;

    private readonly Dictionary<string, HashSet<string>> hidden = new(StringComparer.Ordinal);

    private PackageCallbacks(CoreProgram program)
    {
        this.program = program;
        interfaces = program.Interfaces.DistinctBy(static i => i.Name, StringComparer.Ordinal).ToDictionary(static i => i.Name, StringComparer.Ordinal);
        packageFunctions = program.LibraryInterfaceMembers.Count == 0
            ? []
            : program.Functions.Where(static f => f.Library is not null).ToDictionary(static f => f.Name, StringComparer.Ordinal);
        if (program.LibraryInterfaceMembers.Count > 0)
        {
            FindHidden();
        }
    }

    public static PackageCallbacks Of(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return Known.GetValue(program, static p => new PackageCallbacks(p));
    }

    public IEnumerable<string> From(CoreExpression expression)
    {
        if (program.LibraryInterfaceMembers.Count == 0)
        {
            return [];
        }

        switch (expression)
        {
            case CoreCall call when packageFunctions.TryGetValue(call.Function, out CoreFunction? callee):
                return Called(call.Arguments, callee.Parameters, []);
            case CoreInterfaceCall call when program.LibraryInterfaceMembers.ContainsKey((call.Interface, call.Member)):
                return Called(call.Arguments, Member(call.Interface, call.Member)?.Parameters ?? [], Hidden(call.Interface));
            default:
                return [];
        }
    }

    private HashSet<string> Called(IReadOnlyList<CoreExpression> arguments, IReadOnlyList<CoreLocal> parameters, IEnumerable<string> held)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        var received = new HashSet<string>(held, StringComparer.Ordinal);
        for (int i = 0; i < arguments.Count; i++)
        {
            CoreType given = arguments[i].Type;
            CoreType wanted = i < parameters.Count ? parameters[i].Type : given;
            string? provided = wanted.Kind == CoreTypeKind.Interface ? wanted.Name : wanted.InterfaceLimit;
            if (provided is null || given.Kind != CoreTypeKind.Record)
            {
                AddHeld(wanted, received, []);
            }
            else if (program.LibraryTypes.ContainsKey(given.Name))
            {
                AddHeld(given, received, []);
            }
            else
            {
                string record = program.FindDataType(given.Name)?.GenericDefinition ?? given.Name;
                reached.UnionWith(program.InterfaceImplementations
                    .Where(pair => pair.Key.Interface == provided && pair.Key.Record == record).Select(static pair => pair.Value));
                AddGivenBack(provided, received);
            }
        }

        Close(received);
        reached.UnionWith(program.InterfaceImplementations
            .Where(pair => received.Contains(pair.Key.Interface) && !packageFunctions.ContainsKey(pair.Value)).Select(static pair => pair.Value));
        return reached;
    }

    private void FindHidden()
    {
        foreach (CoreDataType data in program.DataTypes.Where(d => program.LibraryTypes.ContainsKey(d.Name)))
        {
            var fields = new HashSet<string>(StringComparer.Ordinal);
            AddHeld(data.Type, fields, []);
            foreach (string provided in program.ProvidedInterfaces.GetValueOrDefault(data.Name) ?? [])
            {
                Hidden(provided).UnionWith(fields);
            }
        }

        var signatures = packageFunctions.Values.Select(static f => (f.Parameters, f.ReturnType, Receiver: (string?)null))
            .Concat(program.LibraryInterfaceMembers.Keys.Select(key => (Key: key, Member: Member(key.Interface, key.Member)))
                .Where(static found => found.Member is not null)
                .Select(static found => (found.Member!.Parameters, found.Member.ReturnType, Receiver: (string?)found.Key.Interface))).ToList();
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach ((IReadOnlyList<CoreLocal> parameters, CoreType result, string? receiver) in signatures)
            {
                var received = new HashSet<string>(StringComparer.Ordinal);
                var given = new HashSet<string>(StringComparer.Ordinal);
                AddHeld(result, given, []);
                foreach (CoreLocal parameter in parameters)
                {
                    AddHeld(parameter.Type, received, []);
                    if (parameter.Kind == CoreLocalKind.MutParameter)
                    {
                        AddHeld(parameter.Type, given, []);
                    }
                }

                if (receiver is not null)
                {
                    received.UnionWith(Hidden(receiver));
                }

                Close(received);
                foreach (CoreLocal handed in received.SelectMany(name => interfaces.GetValueOrDefault(name)?.Members ?? []).SelectMany(static m => m.Parameters))
                {
                    AddHeld(handed.Type, given, []);
                }

                foreach (string holder in given)
                {
                    int count = Hidden(holder).Count;
                    Hidden(holder).UnionWith(received);
                    grew |= Hidden(holder).Count > count;
                }
            }
        }
    }

    private void Close(HashSet<string> received)
    {
        var pending = new Stack<string>(received);
        while (pending.TryPop(out string? next))
        {
            var more = new HashSet<string>(Hidden(next), StringComparer.Ordinal);
            AddGivenBack(next, more);
            foreach (string name in more.Where(received.Add))
            {
                pending.Push(name);
            }
        }
    }

    private void AddGivenBack(string name, HashSet<string> held)
    {
        foreach (CoreInterfaceMember member in interfaces.GetValueOrDefault(name)?.Members ?? [])
        {
            AddHeld(member.ReturnType, held, []);
            foreach (CoreLocal parameter in member.Parameters.Where(static p => p.Kind == CoreLocalKind.MutParameter))
            {
                AddHeld(parameter.Type, held, []);
            }
        }
    }

    private void AddHeld(CoreType type, HashSet<string> held, HashSet<string> seen)
    {
        if (type.Kind == CoreTypeKind.Interface)
        {
            held.Add(type.Name);
        }

        if (type.InterfaceLimit is { } limit)
        {
            held.Add(limit);
        }

        foreach (CoreType argument in type.Arguments)
        {
            AddHeld(argument, held, seen);
        }

        if (!type.IsData || !seen.Add(type.Name))
        {
            return;
        }

        if (!program.LibraryTypes.ContainsKey(type.Name))
        {
            held.UnionWith(program.ProvidedInterfaces.GetValueOrDefault(type.Name) ?? []);
        }

        foreach (CoreField field in program.FindDataType(type.Name)?.Cases.SelectMany(static c => c.Fields) ?? [])
        {
            AddHeld(field.Type, held, seen);
        }
    }

    private HashSet<string> Hidden(string name)
    {
        if (!hidden.TryGetValue(name, out HashSet<string>? held))
        {
            held = new HashSet<string>(StringComparer.Ordinal);
            hidden[name] = held;
        }

        return held;
    }

    private CoreInterfaceMember? Member(string name, string member) =>
        interfaces.GetValueOrDefault(name)?.Members.FirstOrDefault(m => string.Equals(m.Name, member, StringComparison.Ordinal));
}
