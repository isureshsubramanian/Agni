using System.Reflection.Metadata.Ecma335;

namespace Agni.Emit;

internal sealed partial class MetadataEmitter
{
    private static bool EncodeReferenceInstruction(Instruction instruction, InstructionEncoder encoder)
    {
        if (instruction is not ArgumentAddressInstruction address)
        {
            return false;
        }

        encoder.LoadArgumentAddress(address.Index);
        return true;
    }
}
