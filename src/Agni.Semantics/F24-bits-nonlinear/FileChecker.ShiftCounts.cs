using System.Globalization;
using Agni.Diagnostics;
using Agni.Syntax;

namespace Agni.Semantics;

internal sealed partial class FileChecker
{
    private const int LastShiftCount = 63;

    private void ReportWrittenShiftCount(BinarySyntax shift, bool maths)
    {
        if (WrittenNumber(shift.Right, maths) is not long count || count is >= 0 and <= LastShiftCount
            || !_types.TryGetValue(shift.Node, out AgniType? type) || type.Plain != AgniType.IntType)
        {
            return;
        }

        string written = Formatter.OneLine(_tree, shift.Node);
        string amount = count.ToString(CultureInfo.InvariantCulture);
        Report(
            DiagnosticCodes.ShiftCountOutOfRange,
            shift.Right.Span,
            $"'{written}' shifts by {amount} places, but an Int has only 64 bits, so a shift is by 0 to 63 places; "
            + "this one would always stop the program. Use an amount from 0 to 63.");
    }
}
