using System.Collections.Immutable;
using System.Text;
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

    private string FormatInterfaceValue(object? value, string aliases)
    {
        var text = new StringBuilder();
        var pending = new Stack<(object? Value, bool Quote)>();
        pending.Push((value, false));
        while (pending.TryPop(out var item))
        {
            switch (item.Value)
            {
                case CoreDataValue record:
                    AppendData(record);
                    break;
                case ImmutableList<object?> list:
                    AppendList(list, "[", "]");
                    break;
                case CoreMapValue map:
                    text.Append(map.Keys.Count == 0 ? "[:" : "[");
                    pending.Push(("]", false));
                    for (int i = map.Keys.Count - 1; i >= 0; i--)
                    {
                        object? key = map.Keys[i];
                        pending.Push((map.Values[key!], true));
                        pending.Push((": ", false));
                        pending.Push((key, true));
                        PushSeparator(i);
                    }

                    break;
                case CoreSetValue set:
                    AppendList(set.Items, "Set([", "])");
                    break;
                case CoreKeeperValue keeper:
                    text.Append(keeper.Type.AsSpan(keeper.Type.LastIndexOf('.') + 1));
                    break;
                case CoreClosure:
                    text.Append("fn");
                    break;
                case CoreSequence:
                    text.Append("Sequence");
                    break;
                default:
                    text.Append(InterfaceText.FormatItem(item.Value, item.Quote, aliases));
                    break;
            }
        }

        return text.ToString();

        void PushSeparator(int index)
        {
            if (index > 0)
            {
                pending.Push((", ", false));
            }
        }

        void AppendList(ImmutableList<object?> list, string start, string end)
        {
            text.Append(start);
            pending.Push((end, false));
            for (int i = list.Count - 1; i >= 0; i--)
            {
                pending.Push((list[i], true));
                PushSeparator(i);
            }
        }

        void AppendData(CoreDataValue record)
        {
            CoreDataType type = _program.FindDataType(record.Type)
                ?? throw new InvalidOperationException($"The core form has no type {record.Type}.");
            if (type.Origin == CoreDataOrigin.ForeignError)
            {
                text.Append(ValueText.ForeignErrorText).Append((string?)record.Fields[0])
                    .Append(" (").Append((string?)record.Fields[1]).Append(')');
                return;
            }

            if (type.Origin == CoreDataOrigin.LibraryError)
            {
                text.Append((string?)record.Fields[CoreBuiltInData.LibraryErrorMessage]);
                return;
            }

            CoreCase made = type.FindCase(record.Case)!;
            text.Append(made.Name);
            if (record.Fields.Count == 0 && type.Origin != CoreDataOrigin.Result)
            {
                return;
            }

            text.Append('(');
            pending.Push((")", false));
            bool positional = type.Origin is CoreDataOrigin.Option or CoreDataOrigin.Result;
            for (int i = record.Fields.Count - 1; i >= 0; i--)
            {
                pending.Push((record.Fields[i], true));
                if (!positional)
                {
                    pending.Push((made.Fields[i].Name + ": ", false));
                }

                PushSeparator(i);
            }
        }
    }

    private static long HashData(object? value) => value switch
    {
        ImmutableList<object?> items => HashParts(items.Count, items),
        CoreDataValue data => HashParts(StringComparer.Ordinal.GetHashCode(data.Case), data.Fields),
        CoreMapValue map => map.Values.Aggregate((long)map.Values.Count,
            static (hash, pair) => hash ^ ItemCounts.CombineItemHashes(HashData(pair.Key), HashData(pair.Value))),
        CoreSetValue set => set.Members.Aggregate((long)set.Members.Count, static (hash, member) => hash ^ HashData(member)),
        _ => AgniOrder.EqualityHash(value),
    };

    private static long HashParts(long start, IEnumerable<object?> parts) =>
        parts.Aggregate(start, static (hash, part) => ItemCounts.CombineItemHashes(hash, HashData(part)));

    private static bool EqualData(object left, object right) => (left, right) switch
    {
        (CoreDataValue a, CoreDataValue b) => a.Case == b.Case && a.Fields.Count == b.Fields.Count
            && a.Fields.Zip(b.Fields).All(pair => AgniOrder.Equal(pair.First, pair.Second, EqualData)),
        (CoreMapValue a, CoreMapValue b) => a.Values.Count == b.Values.Count
            && a.Values.All(pair => b.Values.TryGetValue(pair.Key, out object? other) && AgniOrder.Equal(pair.Value, other, EqualData)),
        (CoreSetValue a, CoreSetValue b) => a.Members.SetEquals(b.Members),
        _ => false,
    };
}
