using Agni.Diagnostics;
using Agni.Semantics;

namespace Agni.Core;

internal static class ForeignLowering
{
    public static CoreForeignCall Lower(ForeignBinding binding, IReadOnlyList<CoreExpression> arguments, TextSpan span)
    {
        if (!binding.CanRunBeforeF10)
        {
            throw new NotSupportedException(
                $"The binding {binding.Describe()} gives back a failure or absent value, which needs F10; the checker should have refused it.");
        }

        CoreType returnType = CoreLowering.TypeOf(binding.ReturnType);
        var target = new CoreForeignTarget(
            binding.TypeName,
            binding.MemberName,
            binding.LibraryName,
            [.. binding.ParameterTypes.Select(CoreLowering.TypeOf)],
            returnType,
            binding.ChecksAbsentResult,
            binding.NarrowedParameters,
            binding.NarrowedReturn);
        return new CoreForeignCall(target, arguments, returnType, span);
    }
}
