using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? Dispatch(CoreInterfaceCall call, Frame frame)
    {
        object? target = Evaluate(call.Target, frame);
        object?[] arguments = [target, .. EvaluateAll(call.Arguments, frame)];
        CoreDataValue record = Data(target is Cell reference ? reference.Value : target);
        string implementation = FindImplementation(record, call.Interface, call.Member)
            ?? throw new InvalidOperationException($"'{record.Type}' does not provide '{call.Interface}.{call.Member}'.");
        return Invoke(_functions[implementation], arguments);
    }

    private string? FindImplementation(CoreDataValue record, string iface, string member)
    {
        string type = record.Type;
        int open = type.IndexOf('<', StringComparison.Ordinal);
        string plain = open < 0 ? type : type[..open];
        if (_program.InterfaceImplementations.TryGetValue((plain, iface, member), out string? found))
        {
            return found;
        }

        return _program.InterfaceImplementations.TryGetValue((record.Case, iface, member), out found)
            || _program.InterfaceImplementations.TryGetValue((record.Type, iface, member), out found)
            ? found
            : null;
    }

    private string FormatInterfaceValue(object? value, bool quoteText = false) => value switch
    {
        CoreDataValue record => FormatInterfaceData(record),
        System.Collections.Immutable.ImmutableList<object?> list =>
            "[" + string.Join(", ", list.Select(item => FormatInterfaceValue(item, quoteText: true))) + "]",
        CoreMapValue map => map.Keys.Count == 0 ? "[:]" : "[" + string.Join(", ", map.Keys.Select(key =>
            FormatInterfaceValue(key, quoteText: true) + ": " + FormatInterfaceValue(map.Values[key!], quoteText: true))) + "]",
        CoreSetValue set => "Set(" + FormatInterfaceValue(set.Items) + ")",
        _ => InterfaceText.FormatItem(value, quoteText),
    };

    private string FormatInterfaceData(CoreDataValue value)
    {
        if (_functions.TryGetValue(CoreDataNames.TextFunction(value.Type), out CoreFunction? helper))
        {
            return (string)Invoke(helper, [value])!;
        }

        CoreDataType data = _program.FindDataType(value.Type)
            ?? throw new InvalidOperationException($"The core form has no type {value.Type}.");
        CoreCase made = data.FindCase(value.Case)!;
        bool positional = data.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result;
        if (made.Fields.Count == 0)
        {
            return data.Origin == CoreDataOrigin.Result ? made.Name + "()" : made.Name;
        }

        return made.Name + "(" + string.Join(", ", value.Fields.Select((field, i) =>
            (positional ? string.Empty : made.Fields[i].Name + ": ") + FormatInterfaceValue(field, quoteText: true))) + ")";
    }

    private bool EqualData(object left, object right) => (left, right) switch
    {
        (CoreDataValue a, CoreDataValue b) => a.Case == b.Case && a.Fields.Count == b.Fields.Count
            && a.Fields.Zip(b.Fields).All(pair => AgniOrder.Equal(pair.First, pair.Second, EqualData)),
        (CoreMapValue a, CoreMapValue b) => a.Values.Count == b.Values.Count
            && a.Values.All(pair => b.Values.TryGetValue(pair.Key, out object? other) && AgniOrder.Equal(pair.Value, other, EqualData)),
        (CoreSetValue a, CoreSetValue b) => a.Members.SetEquals(b.Members),
        _ => false,
    };
}
