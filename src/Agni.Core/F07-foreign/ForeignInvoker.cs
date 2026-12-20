using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using Agni.Metadata.Foreign;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

internal sealed record ForeignOutcome(object? Value, string? StopMessage);

internal static class ForeignInvoker
{
    private static readonly ConcurrentDictionary<string, MethodInfo> Found = new(StringComparer.Ordinal);

    public static ForeignOutcome Invoke(CoreForeignCall call, object?[] arguments, SourceLocation location, TextWriter output, Func<object?, Type, Delegate> adapt, CancellationToken cancellationToken)
    {
        CoreForeignTarget target = call.Target;
        MethodInfo method = Found.GetOrAdd(target.Key + " in " + target.LibraryName, _ => Resolve(target));
        object?[] passed = arguments;
        ParameterInfo[]? parameters = null;
        for (int i = 0; i < target.ParameterTypes.Count; i++)
        {
            if (target.DelegateParameter(i) is not null)
            {
                parameters ??= method.GetParameters();
                if (ReferenceEquals(passed, arguments))
                {
                    passed = (object?[])arguments.Clone();
                }

                passed[i] = adapt(arguments[i], parameters[i].ParameterType);
                continue;
            }

            if (!target.IsNarrowed(i))
            {
                continue;
            }

            long whole = (long)arguments[i]!;
            if (!ForeignChecks.FitsInteger(whole, target.ClrParameters?[i] ?? "System.Int32"))
            {
                return new ForeignOutcome(
                    null,
                    ProgramStop.Format(StopKind.ForeignNumberTooBig, location, ForeignChecks.IntegerDetails(target.FullMemberName, i + 1, target.ClrParameters?[i] ?? "System.Int32")));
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
        catch (Exception error) when (target.CatchesFailure && !CoreMachine.IsControlSignal(error))
        {
            return new ForeignOutcome(Failed(call, error), null);
        }
        catch (Exception error) when (!CoreMachine.IsControlSignal(error))
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignFailed, location, ForeignChecks.FailedDetails(error, target.FullMemberName)));
        }
        finally
        {
            ConsoleRoute.Leave(previous);
        }

        if (target.ChecksAbsentResult && value is null)
        {
            return new ForeignOutcome(
                null,
                ProgramStop.Format(StopKind.ForeignGaveAbsent, location, ForeignChecks.AbsentDetails(target.FullMemberName)));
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

        Type[] parameters = [.. target.ParameterTypes.Select((p, i) => target.DelegateParameter(i) is { } callback ? DelegateTypeOf(callback) : target.IsNarrowed(i) ? Type.GetType(target.ClrParameters?[i] ?? "System.Int32", throwOnError: true)! : ClrTypeOf(p))];
        if (target.PassesNoCancel)
        {
            parameters = [.. parameters, typeof(CancellationToken)];
        }

        MethodInfo? method = type.GetMethod(target.MemberName, BindingFlags.Public | BindingFlags.Static, parameters);
        Type answer = target.NarrowedReturn ? Type.GetType(target.ClrReturn ?? "System.Int32", throwOnError: true)! : ClrTypeOf(target.ReturnType);
        if (method is null || method.IsGenericMethod || method.ReturnType != ForeignWaiting.Returned(answer, target.Wait))
        {
            throw new InvalidOperationException(
                $"The reference interpreter cannot find the .NET method {target.Key} in the .NET it runs on. Build and run the program instead.");
        }

        return method;
    }

    private static Type DelegateTypeOf(ForeignType type) => type switch
    {
        NamedType named => Type.GetType(named.FullName + ", " + named.Assembly, throwOnError: true)!,
        GenericInstanceType generic => DelegateTypeOf(generic.Definition).MakeGenericType([.. generic.Arguments.Select(DelegateTypeOf)]),
        PrimitiveType primitive => Type.GetType(primitive.ClrName, throwOnError: true)!,
        ArrayType { IsSingleDimensionZeroBased: true } array => DelegateTypeOf(array.Element).MakeArrayType(),
        _ => throw new InvalidOperationException("Unsupported .NET delegate type: " + type.Describe()),
    };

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
