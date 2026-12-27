using System.Reflection.Metadata;
using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType DeepStackType = ClrType.Runtime("Agni.Runtime", "DeepValues");

    private bool WalksDeepValues() =>
        (_function.Name.StartsWith(CoreDataNames.EqualsPrefix, StringComparison.Ordinal)
            || _function.Name.StartsWith(CoreDataNames.TextPrefix, StringComparison.Ordinal)
            || CoreNamedProperties.IsProperty(_function.Name))
        && !_function.IsAsync
        && !_function.IsSequence
        && _function.ReturnType.Kind != CoreTypeKind.Nothing
        && _function.Parameters.Count is > 0 and <= OwnDelegates.LargestBuiltIn
        && _function.Parameters.All(static p => p.Kind == CoreLocalKind.Parameter && p.Type.Kind != CoreTypeKind.Captures);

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

    private void WriteStackHop()
    {
        CodeLabel body = _method.DefineLabel();
        _method.Call(_context.Runtime.Method(DeepStackType, "Enough"));
        _method.Branch(ILOpCode.Brtrue, body);
        _method.Emit(ILOpCode.Ldnull);
        _method.LoadFunction(_method, [.. _function.TypeParameters.Select(static (_, i) => ClrType.MethodParameter(i))]);
        ClrType work = CodeGenerator.DelegateOf(CoreType.FunctionOf([.. _function.Parameters.Select(static p => p.Type)], _function.ReturnType));
        _method.NewObject(_context.Runtime.Method(work, ".ctor", ObjectType, ClrType.FromPrimitive(PrimitiveTypeCode.IntPtr)));
        _method.LoadInt32(_function.Parameters.Count);
        _method.NewArray(ObjectType);
        for (int i = 0; i < _function.Parameters.Count; i++)
        {
            _method.Emit(ILOpCode.Dup);
            _method.LoadInt32(i);
            _method.LoadArgument(i);
            BoxIfValue(_function.Parameters[i].Type);
            _method.Emit(ILOpCode.Stelem_ref);
        }

        CallChecked(new MethodTarget(DeepStackType, "ContinueTyped", isStatic: true,
            ObjectType, [ClrType.MethodParameter(0), ClrType.ArrayOf(ObjectType), _context.Library.SourceLocation])
        {
            TypeArguments = [work],
        }, _function.Span);
        _method.UnboxAny(CodeGenerator.ClrTypeOf(_function.ReturnType));
        _method.Return();
        _method.MarkLabel(body);
    }
}
