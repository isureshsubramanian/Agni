using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed record ForeignOutcome(object? Value, string? StopMessage);

internal static class ForeignInvoker
{
    private static readonly ConcurrentDictionary<string, MethodInfo> Found = new(StringComparer.Ordinal);

    public static ForeignOutcome Invoke(CoreForeignCall call, object?[] arguments, CoreProgram program, TextWriter output, CancellationToken cancellationToken)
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
            if (!ForeignChecks.FitsInteger(whole, target.ClrParameters?[i] ?? "System.Int32"))
            {
                return new ForeignOutcome(
                    null,
                    ProgramStop.Format(StopKind.ForeignNumberTooBig, program.Locate(call.Span), ForeignChecks.IntegerDetails(target.FullMemberName, i + 1, target.ClrParameters?[i] ?? "System.Int32")));
            }

            if (ReferenceEquals(passed, arguments))
            {
                passed = (object?[])arguments.Clone();
            }

            passed[i] = Convert.ChangeType(whole, Type.GetType(target.ClrParameters?[i] ?? "System.Int32", throwOnError: true)!, CultureInfo.InvariantCulture);
        }

        if (target.PassesNoCancel)
        {
            passed = [.. passed, CancellationToken.None];
        }

        object? value;
        TextWriter? previous = ConsoleRoute.Enter(output);
        try
        {
            value = method.Invoke(null, BindingFlags.DoNotWrapExceptions, binder: null, passed, CultureInfo.InvariantCulture);
            if (target.Wait != CoreWait.None)
            {
                value = ForeignWaiting.Wait(value, target.Wait, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error) when (target.CatchesFailure)
        {
            return new ForeignOutcome(Failed(call, error), null);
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

        object? kept = target.NarrowedReturn ? Convert.ToInt64(value, CultureInfo.InvariantCulture) : value is string text ? TextBoundary.RepairText(text) : value;
        return new ForeignOutcome(Shaped(call, kept), null);
    }

    private static object? Shaped(CoreForeignCall call, object? value)
    {
        CoreForeignTarget target = call.Target;
        if (target.Shape == CoreForeignShape.Plain)
        {
            return value;
        }

        object? inner = value;
        if (target.MayGiveAbsent)
        {
            string option = CoreBuiltInData.OptionType(target.ReturnType).Name;
            inner = value is null
                ? new CoreDataValue(option, BuiltInTypes.None, [])
                : new CoreDataValue(option, BuiltInTypes.Some, [value]);
        }

        if (!target.CatchesFailure)
        {
            return inner;
        }

        return target.ReturnType == CoreType.Nothing
            ? new CoreDataValue(call.Type.Name, BuiltInTypes.Ok, [])
            : new CoreDataValue(call.Type.Name, BuiltInTypes.Ok, [inner]);
    }

    private static CoreDataValue Failed(CoreForeignCall call, Exception error)
    {
        var failure = new CoreDataValue(
            CoreBuiltInData.ForeignErrorName,
            CoreBuiltInData.ForeignErrorName,
            [call.Target.FullMemberName, ForeignChecks.ErrorKind(error)]);
        return new CoreDataValue(call.Type.Name, BuiltInTypes.Err, [failure]);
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

        Type[] parameters = [.. target.ParameterTypes.Select((p, i) => target.IsNarrowed(i) ? Type.GetType(target.ClrParameters?[i] ?? "System.Int32", throwOnError: true)! : ClrTypeOf(p))];
        if (target.PassesNoCancel)
        {
            parameters = [.. parameters, typeof(CancellationToken)];
        }

        MethodInfo? method = type.GetMethod(target.MemberName, BindingFlags.Public | BindingFlags.Static, parameters);
        Type answer = target.NarrowedReturn ? Type.GetType(target.ClrReturn ?? "System.Int32", throwOnError: true)! : ClrTypeOf(target.ReturnType);
        if (method is null || method.ReturnType != ForeignWaiting.Returned(answer, target.Wait))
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
