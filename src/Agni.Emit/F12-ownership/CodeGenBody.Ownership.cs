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
        if (set.Local.Kind != CoreLocalKind.MutParameter)
        {
            WriteExpression(set.Value);
            Store(set.Local);
            return;
        }

        _method.LoadArgument(set.Local.Index);
        WriteExpression(set.Value);
        _method.StoreIndirect(CodeGenerator.ClrTypeOf(set.Local.Type));
    }

    private void WriteReference(CoreRef reference)
    {
        CoreLocal local = reference.Local;
        if (local.Kind == CoreLocalKind.MutParameter)
        {
            _method.LoadArgument(local.Index);
        }
        else if (local.Index < _function.Parameters.Count)
        {
            _method.LoadArgumentAddress(local.Index);
        }
        else
        {
            _method.LoadLocalAddress(_slots[local.Index]);
        }
    }
}
