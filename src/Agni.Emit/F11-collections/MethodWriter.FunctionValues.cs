using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed record TypeOperandInstruction(ILOpCode Operation, ClrType Type) : Instruction;

internal sealed record LoadFunctionInstruction(MethodWriter Target, IReadOnlyList<ClrType> TypeArguments) : Instruction;

public sealed partial class MethodWriter
{
    internal void Box(ClrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Track(1, 1);
        _instructions.Add(new TypeOperandInstruction(ILOpCode.Box, type));
    }

    internal void UnboxAny(ClrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Track(1, 1);
        _instructions.Add(new TypeOperandInstruction(ILOpCode.Unbox_any, type));
    }

    internal void NewArray(ClrType item)
    {
        ArgumentNullException.ThrowIfNull(item);
        Track(1, 1);
        _instructions.Add(new TypeOperandInstruction(ILOpCode.Newarr, item));
    }

    internal void LoadFunction(MethodWriter target, IReadOnlyList<ClrType> typeArguments)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(typeArguments);
        if (target.Keeper is not null)
        {
            throw new InvalidOperationException("The keeper function " + target.Name + " cannot be used as a function value.");
        }

        Track(0, 1);
        _instructions.Add(new LoadFunctionInstruction(target, [.. typeArguments]));
    }
}
