using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed partial class FunctionLowerer
{
    private static CoreIf CheckedRowValue(FieldSymbol field, AgniType type, CoreLocal value, RowPlace place) =>
        new(
            WebValueLowering.Fits(new CoreRead(value, place.At), type, place.At),
            [],
            [
                Set(place.Problem, RowProblem(field, "the text is not " + WebValueChecks.Wanted(type.Name), place), place.At),
                new CoreJump(CoreJumpKind.Break, place.Loop, null, place.At),
            ],
            place.At);
}
