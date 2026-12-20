using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? Dispatch(CoreInterfaceCall call, Frame frame)
    {
        object? target = Evaluate(call.Target, frame);
        object?[] arguments = [target, .. EvaluateAll(call.Arguments, frame)];
        CoreDataValue record = Data(target is Cell reference ? reference.Value : target);
        string implementation = _program.InterfaceImplementations.TryGetValue((record.Case, call.Interface, call.Member), out string? found)
            ? found
            : throw new InvalidOperationException($"'{record.Type}' does not provide '{call.Interface}.{call.Member}'.");
        return Invoke(_functions[implementation], arguments);
    }

    private bool EqualData(object left, object right) => (left, right) switch
    {
        (CoreDataValue a, CoreDataValue b) => a.Type == b.Type && a.Case == b.Case
            && (bool)Invoke(_functions[CoreDataNames.EqualsFunction(a.Type)], [a, b])!,
        (CoreMapValue a, CoreMapValue b) => a.Values.Count == b.Values.Count
            && a.Values.All(pair => b.Values.TryGetValue(pair.Key, out object? other) && AgniOrder.Equal(pair.Value, other, EqualData)),
        (CoreSetValue a, CoreSetValue b) => a.Members.SetEquals(b.Members),
        _ => false,
    };
}
