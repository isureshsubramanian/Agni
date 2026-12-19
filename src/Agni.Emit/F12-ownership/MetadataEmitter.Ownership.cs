using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private bool EncodeReferenceInstruction(Instruction instruction, InstructionEncoder encoder)
    {
        if (instruction is TypeOperandInstruction operand)
        {
            encoder.OpCode(operand.Operation);
            encoder.Token(TypeHandle(operand.Type));
            return true;
        }

        if (instruction is LoadFunctionInstruction function)
        {
            encoder.OpCode(ILOpCode.Ldftn);
            encoder.Token(function.TypeArguments.Count > 0 ? MethodSpecification(_ownMethods[function.Target], function.TypeArguments) : _ownMethods[function.Target]);
            return true;
        }

        if (instruction is TypedIndirectInstruction typed)
        {
            encoder.OpCode(typed.Store ? ILOpCode.Stobj : ILOpCode.Ldobj);
            encoder.Token(TypeHandle(typed.Type));
            return true;
        }

        if (instruction is not ArgumentAddressInstruction address)
        {
            return false;
        }

        encoder.LoadArgumentAddress(address.Index);
        return true;
    }
}
