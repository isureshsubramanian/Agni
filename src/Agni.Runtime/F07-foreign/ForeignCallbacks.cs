using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Reflection;

namespace Agni.Runtime;

public static class ForeignCallbacks
{
    public static TDelegate ConvertTo<[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] TDelegate>(Delegate callback) where TDelegate : Delegate
    {
        ArgumentNullException.ThrowIfNull(callback);
        return (TDelegate)Adapt(typeof(TDelegate), arguments => Expression.Invoke(Expression.Constant(callback), arguments));
    }

    [RequiresDynamicCode("The Agni interpreter creates delegates at run time.")]
    public static Delegate FromInterpreter([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type delegateType, Func<object?[], object?> callback)
    {
        ArgumentNullException.ThrowIfNull(delegateType);
        ArgumentNullException.ThrowIfNull(callback);
        Type result = AgniTypeOf(delegateType.GetMethod("Invoke")!.ReturnType);
        return Adapt(delegateType, arguments =>
        {
            InvocationExpression call = Expression.Invoke(Expression.Constant(callback),
                Expression.NewArrayInit(typeof(object), arguments.Select(static argument => Expression.Convert(argument, typeof(object)))));
            return result == typeof(void) ? Expression.Block(call, Expression.Empty()) : Expression.Convert(call, result);
        });
    }

    private static Delegate Adapt([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type delegateType, Func<Expression[], Expression> body)
    {
        var invoke = delegateType.GetMethod("Invoke")!;
        ParameterExpression[] parameters = [.. invoke.GetParameters()
            .Select(static parameter => Expression.Parameter(parameter.ParameterType, parameter.Name))];
        Expression[] checkedArguments = [.. parameters.Select(CheckArgument)];
        Expression result = body(checkedArguments);
        if (result.Type != invoke.ReturnType)
        {
            result = Expression.ConvertChecked(result, invoke.ReturnType);
        }

        return Expression.Lambda(delegateType, result, parameters).Compile();
    }

    private static readonly MethodInfo CheckTextMethod = ((Func<string, string>)CheckText).Method;

    private static Expression CheckArgument(ParameterExpression parameter)
    {
        Type agniType = AgniTypeOf(parameter.Type);
        if (agniType != parameter.Type)
        {
            return Expression.Convert(parameter, agniType);
        }

        return agniType == typeof(string)
            ? Expression.Call(CheckTextMethod, parameter)
            : parameter;
    }

    private static Type AgniTypeOf(Type type) =>
        type == typeof(int) || type == typeof(short) || type == typeof(sbyte) || type == typeof(ushort) || type == typeof(uint)
            ? typeof(long)
            : type;

    private static string CheckText(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value;
    }
}
