using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

internal static class ForeignLowering
{
    public static CoreForeignCall Lower(ForeignBinding binding, IReadOnlyList<CoreExpression> arguments, TextSpan span)
    {
        CoreType returnType = CoreNames.SingleFile.TypeOf(binding.ReturnType);
        var target = new CoreForeignTarget(
            binding.TypeName,
            binding.MemberName,
            binding.LibraryName,
            [.. binding.ParameterTypes.Select(CoreNames.SingleFile.TypeOf)],
            returnType,
            binding.ChecksAbsentResult,
            binding.NarrowedParameters,
            binding.NarrowedReturn)
        {
            ClrMemberName = binding.ClrMemberName,
            IsInstance = binding.IsInstance,
            ClrParameters = binding.ClrParameters,
            DelegateParameters = binding.DelegateParameters,
            ClrReturn = binding.ClrReturn,
            Shape = ShapeOf(binding.ReturnForm),
            PassesNoCancel = binding.PassesNoCancel,
            Wait = binding.Wait switch
            {
                ForeignWait.Task => CoreWait.Task,
                ForeignWait.ValueTask => CoreWait.ValueTask,
                _ => CoreWait.None,
            },
        };
        return new CoreForeignCall(target, arguments, target.GivesBack, span);
    }

    private static CoreForeignShape ShapeOf(ForeignReturnForm form) => form switch
    {
        ForeignReturnForm.Plain => CoreForeignShape.Plain,
        ForeignReturnForm.MayBeAbsent => CoreForeignShape.MayBeAbsent,
        ForeignReturnForm.Result => CoreForeignShape.Result,
        _ => CoreForeignShape.ResultMayBeAbsent,
    };
}
