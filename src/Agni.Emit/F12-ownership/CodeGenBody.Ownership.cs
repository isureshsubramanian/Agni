using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    internal static ClrType ParameterType(CoreLocal parameter) =>
        parameter.Kind == CoreLocalKind.MutParameter
            ? ClrType.ByReference(CodeGenerator.ClrTypeOf(parameter.Type))
            : CodeGenerator.ClrTypeOf(parameter.Type);

    private void WriteSet(CoreSet set)
    {
        if (_sequence is not null || set.Local.Kind != CoreLocalKind.MutParameter)
        {
            WriteSetValue(set);
            Store(set.Local);
            return;
        }

        _method.LoadArgument(set.Local.Index);
        WriteSetValue(set);
        _method.StoreIndirect(CodeGenerator.ClrTypeOf(set.Local.Type));
    }

    private void WriteReference(CoreRef reference)
    {
        CoreLocal local = reference.Local;
        if (_entryLocals is not null && local.Index < _function.Parameters.Count && _entryLocals.TryGetValue(local.Index, out LocalSlot? own))
        {
            _method.LoadLocalAddress(own);
        }
        else if (_sequence is null && local.Kind == CoreLocalKind.MutParameter)
        {
            _method.LoadArgument(local.Index);
        }
        else if (_sequence is null && local.Index < _function.Parameters.Count)
        {
            _method.LoadArgumentAddress(local.Index);
        }
        else
        {
            _method.LoadLocalAddress(_slots[local.Index]);
        }
    }
}
