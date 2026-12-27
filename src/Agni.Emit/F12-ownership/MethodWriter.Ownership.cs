using System.Reflection.Metadata;

namespace Agni.Emit;

internal sealed record ArgumentAddressInstruction(int Index) : Instruction;

internal sealed record TypedIndirectInstruction(ClrType Type, bool Store) : Instruction;

public sealed partial class MethodWriter
{
    public void LoadArgumentAddress(int index)
    {
        CheckArgument(index);
        Track(0, 1);
        _instructions.Add(new ArgumentAddressInstruction(index));
    }

    public void LoadIndirect(ClrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Track(1, 1);
        if (type.Kind == ClrTypeKind.GenericMethodParameter)
        {
            _instructions.Add(new TypedIndirectInstruction(type, Store: false));
            return;
        }

        _instructions.Add(new PlainInstruction(IndirectOperation(type, store: false)));
    }

    public void StoreIndirect(ClrType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        Track(2, 0);
        if (type.Kind == ClrTypeKind.GenericMethodParameter)
        {
            _instructions.Add(new TypedIndirectInstruction(type, Store: true));
            return;
        }

        _instructions.Add(new PlainInstruction(IndirectOperation(type, store: true)));
    }

    private static ILOpCode IndirectOperation(ClrType type, bool store)
    {
        if (type.Kind is ClrTypeKind.Defined or ClrTypeKind.GenericInstance || type.Equals(ClrType.AgniText) || type.Equals(ClrType.AnyObject)
            || type is { Kind: ClrTypeKind.Named, IsValueType: false } || CodeGenerator.IsFunctionValue(type))
        {
            return store ? ILOpCode.Stind_ref : ILOpCode.Ldind_ref;
        }

        if (type.Equals(ClrType.AgniInt))
        {
            return store ? ILOpCode.Stind_i8 : ILOpCode.Ldind_i8;
        }

        if (type.Equals(ClrType.AgniFloat))
        {
            return store ? ILOpCode.Stind_r8 : ILOpCode.Ldind_r8;
        }

        if (type.Equals(ClrType.AgniBool) || type.Equals(ClrType.AgniByte))
        {
            return store ? ILOpCode.Stind_i1 : ILOpCode.Ldind_u1;
        }

        throw new ArgumentException("A value of type " + type.Key + " cannot be read or written through a reference.", nameof(type));
    }
}
