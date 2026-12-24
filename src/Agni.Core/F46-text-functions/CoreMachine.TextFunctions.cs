using System.Collections.Immutable;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private object? ApplyTextFunction(CorePrimitive primitive, object?[] a)
    {
        if (primitive.Operation == CoreOperation.TextJoin)
        {
            string[] pieces = [.. ((ImmutableList<object?>)a[0]!).Select(static piece => (string)piece!)];
            var separator = (string)a[1]!;
            CheckTextSize(AgniText.JoinedLength(pieces, separator), primitive.Span);
            return string.Join(separator, pieces);
        }

        var text = (string)a[0]!;
        string type = primitive.Type.Name;
        switch (primitive.Operation)
        {
            case CoreOperation.TextTrim:
                return AgniText.Trim(text);
            case CoreOperation.TextToUpper:
                return AgniText.ToUpper(text);
            case CoreOperation.TextToLower:
                return AgniText.ToLower(text);
            case CoreOperation.TextFind:
                long place = AgniText.PlaceOf(text, (string)a[1]!);
                return place < 0 ? new CoreDataValue(type, BuiltInTypes.None, []) : new CoreDataValue(type, BuiltInTypes.Some, [place]);
            case CoreOperation.TextSplit:
                CheckTextToFind((string)a[1]!, (string)a[2]!, primitive.Span);
                return ImmutableList.CreateRange<object?>(AgniText.Pieces(text, (string)a[1]!));
            case CoreOperation.TextLines:
                return ImmutableList.CreateRange<object?>(AgniText.LinesOf(text));
            case CoreOperation.TextReplace:
                CheckTextToFind((string)a[1]!, (string)a[3]!, primitive.Span);
                CheckTextSize(AgniText.ReplacedLength(text, (string)a[1]!, (string)a[2]!), primitive.Span);
                return text.Replace((string)a[1]!, (string)a[2]!, StringComparison.Ordinal);
            case CoreOperation.TextToInt:
                return AgniText.TryToInt(text, out long whole, out string? notWhole)
                    ? new CoreDataValue(type, BuiltInTypes.Ok, [whole])
                    : new CoreDataValue(type, BuiltInTypes.Err, [notWhole]);
            default:
                return AgniText.TryToFloat(text, out double number, out string? notNumber)
                    ? new CoreDataValue(type, BuiltInTypes.Ok, [number])
                    : new CoreDataValue(type, BuiltInTypes.Err, [notNumber]);
        }
    }

    private void CheckTextToFind(string part, string where, TextSpan at)
    {
        if (part.Length == 0)
        {
            throw Stop(StopKind.EmptyTextToFind, at, where);
        }
    }

    private void CheckTextSize(long length, TextSpan at)
    {
        if (length > SizeLimit.LargestText)
        {
            throw Stop(StopKind.TooLarge, at, SizeLimit.Details("text", "UTF-16 code units", SizeLimit.LargestText));
        }
    }
}
