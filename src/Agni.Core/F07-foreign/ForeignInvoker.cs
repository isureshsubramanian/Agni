using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Core;

internal sealed record ForeignOutcome(object? Value, string? StopMessage);

internal static class ForeignInvoker
{
    private static readonly ConcurrentDictionary<string, MethodInfo> Found = new(StringComparer.Ordinal);

    public static ForeignOutcome Invoke(CoreForeignCall call, object?[] arguments, CoreProgram program, TextWriter output)
    {
        CoreForeignTarget target = call.Target;
        MethodInfo method = Found.GetOrAdd(target.Key + " in " + target.LibraryName, _ => Resolve(target));
        object?[] passed = arguments;
        for (int i = 0; i < target.ParameterTypes.Count; i++)
        {
            if (!target.IsNarrowed(i))
            {
                continue;
            }

            long whole = (long)arguments[i]!;
            if (!ForeignChecks.FitsInt32(whole))
            {
                return new ForeignOutcome(
                    null,
                    ProgramStop.Format(StopKind.ForeignNumberTooBig, program.Locate(call.Span), ForeignChecks.TooBigDetails(target.FullMemberName, i + 1)));
            }

            if (ReferenceEquals(passed, arguments))
            {
                passed = (object?[])arguments.Clone();
            }

            passed[i] = (int)whole;
        }

        object? value;
        TextWriter? previous = ConsoleRoute.Enter(output);
        try
        {
            value = method.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, passed, CultureInfo.InvariantCulture);
        }
        catch (Exception error)
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignFailed, program.Locate(call.Span), ForeignChecks.FailedDetails(error, target.FullMemberName)));
        }
        finally
        {
            ConsoleRoute.Leave(previous);
        }

        if (target.ChecksAbsentResult && value is null)
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignGaveAbsent, program.Locate(call.Span), ForeignChecks.AbsentDetails(target.FullMemberName)));
        }

        return new ForeignOutcome(target.NarrowedReturn ? (long)(int)value! : value, null);
    }

    private static MethodInfo Resolve(CoreForeignTarget target)
    {
        Type? type = (target.LibraryName is null ? null : Type.GetType(target.TypeName + ", " + target.LibraryName, throwOnError: false))
            ?? Type.GetType(target.TypeName, throwOnError: false);
        if (type is null)
        {
            throw new InvalidOperationException(
                $"The reference interpreter cannot find the .NET type '{target.TypeName}' in the .NET it runs on, so it cannot call {target.Key}. Build and run the program instead.");
        }

        Type[] parameters = [.. target.ParameterTypes.Select((p, i) => target.IsNarrowed(i) ? typeof(int) : ClrTypeOf(p))];
        MethodInfo? method = type.GetMethod(target.MemberName, BindingFlags.Public | BindingFlags.Static, parameters);
        if (method is null || method.ReturnType != (target.NarrowedReturn ? typeof(int) : ClrTypeOf(target.ReturnType)))
        {
            throw new InvalidOperationException(
                $"The reference interpreter cannot find the .NET method {target.Key} in the .NET it runs on. Build and run the program instead.");
        }

        return method;
    }

    private static Type ClrTypeOf(CoreType type) => type.Kind switch
    {
        CoreTypeKind.IntType => typeof(long),
        CoreTypeKind.FloatType => typeof(double),
        CoreTypeKind.Bool => typeof(bool),
        CoreTypeKind.Text => typeof(string),
        CoreTypeKind.Byte => typeof(byte),
        _ => typeof(void),
    };
}
