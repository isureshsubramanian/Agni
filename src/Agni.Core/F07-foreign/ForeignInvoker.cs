using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Agni.Runtime;

namespace Agni.Core;

internal sealed record ForeignOutcome(object? Value, string? StopMessage);

internal static class ForeignInvoker
{
    private static readonly ConcurrentDictionary<string, MethodInfo> Found = new(StringComparer.Ordinal);

    public static ForeignOutcome Invoke(CoreForeignCall call, object?[] arguments, CoreProgram program)
    {
        CoreForeignTarget target = call.Target;
        MethodInfo method = Found.GetOrAdd(target.Key + " in " + target.LibraryName, _ => Resolve(target));
        object? value;
        try
        {
            value = method.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, arguments, CultureInfo.InvariantCulture);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignFailed, program.Locate(call.Span), ForeignChecks.FailedDetails(error, target.FullMemberName)));
        }

        if (target.ChecksAbsentResult && value is null)
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignGaveAbsent, program.Locate(call.Span), ForeignChecks.AbsentDetails(target.FullMemberName)));
        }

        return new ForeignOutcome(value, null);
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

        Type[] parameters = [.. target.ParameterTypes.Select(ClrTypeOf)];
        MethodInfo? method = type.GetMethod(target.MemberName, BindingFlags.Public | BindingFlags.Static, parameters);
        if (method is null || method.ReturnType != ClrTypeOf(target.ReturnType))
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
