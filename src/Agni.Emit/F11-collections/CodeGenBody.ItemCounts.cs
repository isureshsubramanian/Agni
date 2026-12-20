using Agni.Core;

namespace Agni.Emit;

internal sealed partial class CodeGenBody
{
    private bool WriteItemCounts(CorePrimitive primitive)
    {
        RuntimeData runtime = _context.Runtime;
        IReadOnlyList<CoreExpression> args = primitive.Arguments;
        switch (primitive.Operation)
        {
            case CoreOperation.HashItem:
                WriteExpression(args[0]);
                BoxIfValue(args[0].Type);
                _method.Call(runtime.Method(ClrType.Runtime(RuntimeData.Namespace, "ItemCounts"), "HashItem", ObjectType));
                return true;
            case CoreOperation.CombineItemHashes:
                WriteExpression(args[0]);
                WriteExpression(args[1]);
                _method.Call(runtime.Method(ClrType.Runtime(RuntimeData.Namespace, "ItemCounts"), "CombineItemHashes", ClrType.AgniInt, ClrType.AgniInt));
                return true;
            case CoreOperation.ListSameItems:
                WriteOperand(args[0], quiet: true);
                WriteOperand(args[1], quiet: true);
                WriteExpression(args[2]);
                WriteExpression(args[3]);
                ClrType list = CodeGenerator.ClrTypeOf(args[0].Type);
                _method.Call(runtime.Method(list, "SameItems", list, CodeGenerator.ClrTypeOf(args[2].Type), CodeGenerator.ClrTypeOf(args[3].Type)));
                return true;
            default:
                return false;
        }
    }
}
