using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

internal static class ForeignLowering
{
    public static CoreForeignCall Lower(ForeignBinding binding, IReadOnlyList<AgniType> parameters,
        IReadOnlyList<AgniType> typeArguments, CoreNames names, IReadOnlyList<CoreExpression> arguments, TextSpan span)
    {
        CoreType BoundType(AgniType type) => names.TypeOf(ForeignGenericBinding.Instantiate(type, parameters, typeArguments));
        CoreType returnType = BoundType(binding.ReturnType);
        ForeignGenericBinding? generic = binding.Generic?.Close(parameters, typeArguments);
        var target = new CoreForeignTarget(
            binding.TypeName,
            binding.MemberName,
            binding.LibraryName,
            [.. binding.ParameterTypes.Select(BoundType)],
            returnType,
            binding.ReturnForm is ForeignReturnForm.Plain or ForeignReturnForm.Result
                && (returnType.Kind is CoreTypeKind.Text or CoreTypeKind.ForeignObject || generic?.ReturnsArray == true),
            binding.NarrowedParameters,
            binding.NarrowedReturn)
        {
            Generic = generic,
            ClrValueParameters = binding.ParameterTypes.Any(p => p.ForeignClrValueType is not null)
                ? [.. binding.ParameterTypes.Select(p => p.ForeignClrValueType)] : null,
            ClrValueReturn = binding.ReturnType.ForeignClrValueType,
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
