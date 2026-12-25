using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private static readonly ClrType SignalType = ClrType.Runtime("Agni.Runtime", "WorkSignal");

    private LocalSlot? _signal;
    private int _loopsAround;

    private bool StopsEarly => _context.StopsEarly(_function.Name);

    private void OpenLoop()
    {
        if (_loopsAround++ == 0)
        {
            WriteSignalRead();
        }
    }

    private void CloseLoop() => _loopsAround--;

    private void WriteSignalReadAfterYield()
    {
        if (_loopsAround > 0)
        {
            WriteSignalRead();
        }
    }

    private void WriteSignalRead()
    {
        if (!StopsEarly)
        {
            return;
        }

        _signal ??= _method.DeclareLocal(SignalType, null);
        _method.Call(_context.Runtime.Method(SignalType, "get_Current"));
        _method.StoreLocal(_signal);
    }

    private void WriteTurnCheck()
    {
        if (StopsEarly)
        {
            _method.LoadLocal(_signal!);
            WriteStopWhenOn();
        }
    }

    private void WriteCallCheck()
    {
        if (StopsEarly)
        {
            _method.Call(_context.Runtime.Method(SignalType, "get_Current"));
            WriteStopWhenOn();
        }
    }

    private void WriteStopWhenOn()
    {
        CodeLabel goOn = _method.DefineLabel();
        _method.Call(_context.Runtime.Method(SignalType, "get_IsOn"));
        _method.Branch(ILOpCode.Brfalse, goOn);
        _method.Call(_context.Runtime.Method(SignalType, "End"));
        _method.Emit(ILOpCode.Throw);
        _method.MarkLabel(goOn);
    }
}
