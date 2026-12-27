using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType GuardType = ClrType.Runtime("Agni.Runtime", "AgniGuard");

    private OpenedGuard? _guard;

    private bool NeedsGuard() => CheckedReach.NeedsGuard(_function);

    private void WriteGuarded()
    {
        OpenGuard(CodeGenerator.ClrTypeOf(_function.ReturnType));
        WriteBody();
        CloseGuard();
    }

    private void OpenGuard(ClrType result)
    {
        LocalSlot guard = _method.DeclareLocal(GuardType, null);
        _method.NewObject(_context.Runtime.Method(GuardType, ".ctor"));
        _method.StoreLocal(guard);
        _guard = new OpenedGuard(guard, result.IsVoid ? null : _method.DeclareLocal(result, null), _method.DefineLabel(), _method.DefineLabel());
        _method.MarkLabel(_guard.Start);
    }

    private void CloseGuard()
    {
        if (_guard is not { } guard)
        {
            return;
        }

        _guard = null;
        CodeLabel handler = _method.DefineLabel();
        CodeLabel failed = _method.DefineLabel();
        ClrType error = Catalog().FindType("System.Exception").Value;
        handler.Depth = 1;
        _method.MarkLabel(handler);
        _method.MarkHiddenSequencePoint();
        _method.LoadLocal(guard.Value);
        _method.Call(_context.Runtime.Method(GuardType, "Failed", error, GuardType));
        _method.Branch(ILOpCode.Leave, failed);
        _method.MarkLabel(failed);
        _method.LoadLocal(guard.Value);
        if (_method.IsRuntimeAsync)
        {
            _method.Call(_context.Runtime.Method(GuardType, "Settle"));
            AsyncCode.WriteWait(_method, Catalog(), Agni.Core.CoreWait.Task, ClrType.Void);
        }
        else
        {
            _method.Call(_context.Runtime.Method(GuardType, "PassOn"));
        }

        _method.Emit(ILOpCode.Ldnull);
        _method.Emit(ILOpCode.Throw);
        _method.MarkLabel(guard.Done);
        if (guard.Result is { } result)
        {
            _method.LoadLocal(result);
        }

        _method.Return();
        _method.AddCatchRegion(new CatchRegion(guard.Start, handler, handler, failed, error));
    }

    private void WriteReturn()
    {
        if (_guard is not { } guard)
        {
            _method.Return();
            return;
        }

        if (guard.Result is { } result)
        {
            _method.StoreLocal(result);
        }

        _method.Branch(ILOpCode.Leave, guard.Done);
    }

    private void CallGuard(string method, ClrType given)
    {
        _method.LoadLocal((_guard ?? throw new InvalidOperationException("The function " + _function.Name + " has no guard for " + method + ".")).Value);
        _method.Call(_context.Runtime.Method(GuardType, method, given, GuardType));
    }

    private sealed record OpenedGuard(LocalSlot Value, LocalSlot? Result, CodeLabel Start, CodeLabel Done);
}
