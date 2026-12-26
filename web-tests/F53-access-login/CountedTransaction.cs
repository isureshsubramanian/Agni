using System.Reflection;

namespace Agni.Web.Tests.Access;

public class CountedTransaction : DispatchProxy
{
    private object? _inner;
    private Action<string>? _count;

    internal void Of(object inner, Action<string> count) => (_inner, _count) = (inner, count);

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        _count?.Invoke(targetMethod?.Name ?? string.Empty);
        return targetMethod?.Invoke(_inner, args);
    }
}
