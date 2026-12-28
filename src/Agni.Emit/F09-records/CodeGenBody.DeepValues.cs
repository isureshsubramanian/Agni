using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private bool PrintsByRuntime() =>
        _function.Name.StartsWith(CoreDataNames.TextPrefix, StringComparison.Ordinal)
        && _function.Parameters.Count == 1
        && _function.Parameters[0].Kind == CoreLocalKind.Parameter
        && _function.ReturnType.Kind == CoreTypeKind.Text
        && PrintedByRuntime(_function.Parameters[0].Type);

    private static bool PrintedByRuntime(CoreType type) => type.IsData || type.IsComposite;

    private bool ComparesByRuntime()
    {
        bool equals = _function.Name.StartsWith(CoreDataNames.EqualsPrefix, StringComparison.Ordinal)
            && _function.Parameters.Count == 2 && _function.ReturnType.Kind == CoreTypeKind.Bool;
        bool hash = _function.Name.StartsWith(CoreNamedProperties.Prefix + "item_hash$", StringComparison.Ordinal)
            && _function.Parameters.Count == 1 && _function.ReturnType.Kind == CoreTypeKind.IntType;
        return (equals || hash)
            && _function.Parameters.All(static p => p.Kind == CoreLocalKind.Parameter && (p.Type.IsData || p.Type.IsComposite));
    }

    private void WriteRuntimeCompare()
    {
        for (int i = 0; i < _function.Parameters.Count; i++)
        {
            _method.LoadArgument(i);
            BoxIfValue(_function.Parameters[i].Type);
        }

        ClrType compare = ClrType.Runtime("Agni.Runtime", "DeepCompare");
        _method.Call(_function.Parameters.Count == 2
            ? _context.Runtime.Method(compare, "Equal", ObjectType, ObjectType)
            : _context.Runtime.Method(compare, "Hash", ObjectType));
        _method.Return();
        _reachable = false;
    }

    private void WriteRuntimeText()
    {
        _method.LoadArgument(0);
        BoxIfValue(_function.Parameters[0].Type);
        CallValueText(_function.Span);
        _method.Return();
        _reachable = false;
    }

    private void CallValueText(Agni.Diagnostics.TextSpan span) =>
        CallChecked(_context.Runtime.Method(ClrType.Runtime("Agni.Runtime", "ValueText"), "Of", ObjectType, _context.Library.SourceLocation), span);

    private bool WriteRuntimeTextCall(CoreCall call)
    {
        if (!call.Function.StartsWith(CoreDataNames.TextPrefix, StringComparison.Ordinal) || call.Arguments.Count != 1
            || !PrintedByRuntime(call.Arguments[0].Type))
        {
            return false;
        }

        WriteExpression(call.Arguments[0]);
        BoxIfValue(call.Arguments[0].Type);
        CallValueText(call.Span);
        return true;
    }
}
