using System.Runtime.CompilerServices;
using Agni.Core;
using Agni.Runtime;

namespace Agni.Obligations;

internal static class ExitCodeCheck
{
    private static readonly ConditionalWeakTable<CoreFunction, CoreCheck> Known = [];

    public static CoreCheck? Of(CoreProgram program, CoreFunction function) =>
        ReferenceEquals(program.Main, function) && function.ReturnType.Kind == CoreTypeKind.IntType
            && CoreWalk.Statements(function.Body).OfType<CoreJump>().Any(static j => j is { Kind: CoreJumpKind.Return, Value: not CoreConstant { Value: long and >= CheckedProgram.SmallestExitCode and <= CheckedProgram.LargestExitCode } })
            ? Known.GetValue(function, static main => new CoreCheck(CoreCheckKind.Assert, new CoreConstant(CoreType.Bool, true, main.NameSpan), "the exit code is 0 to 255", main.NameSpan) { IsExitCode = true })
            : null;
}
