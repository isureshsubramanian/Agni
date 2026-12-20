using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private StopSignal TextIndexStop(CorePrimitive primitive, string details) =>
        new(ProgramStop.Format(StopKind.TextIndexOutOfRange, _program.Locate(primitive.Span), details), _promiseOwner);

    private object? ApplyText(CorePrimitive primitive, object?[] a)
    {
        var text = (string)a[0]!;
        switch (primitive.Operation)
        {
            case CoreOperation.TextLength:
                return AgniText.Length(text);
            case CoreOperation.TextPart:
                return AgniText.TryPart(text, (long)a[1]!, (long)a[2]!)
                    ?? throw TextIndexStop(primitive, AgniText.RangeDetails(text, (long)a[1]!, (long)a[2]!, (string)a[3]!));
            case CoreOperation.TextAt:
                return AgniText.TryAt(text, (long)a[1]!)
                    ?? throw TextIndexStop(primitive, AgniText.IndexDetails(text, (long)a[1]!, (string)a[2]!));
            case CoreOperation.TextContains:
                return AgniText.Contains(text, (string)a[1]!);
            case CoreOperation.TextStartsWith:
                return AgniText.StartsWith(text, (string)a[1]!);
            default:
                return AgniText.EndsWith(text, (string)a[1]!);
        }
    }
}
