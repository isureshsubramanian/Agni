using System.Reflection.Metadata;

namespace Agni.Emit;

internal enum LocalAccess
{
    Load = 0,
    Store = 1,
    Address = 2,
}

internal abstract record Instruction;

internal sealed record PlainInstruction(ILOpCode Operation) : Instruction;

internal sealed record Int32Instruction(int Value) : Instruction;

internal sealed record Int64Instruction(long Value) : Instruction;

internal sealed record DoubleInstruction(double Value) : Instruction;

internal sealed record TextInstruction(string Value) : Instruction;

internal sealed record ArgumentInstruction(int Index, bool Store) : Instruction;

internal sealed record LocalInstruction(int Index, LocalAccess Access) : Instruction;

internal sealed record BranchInstruction(ILOpCode Operation, CodeLabel Target) : Instruction;

internal sealed record MarkInstruction(CodeLabel Label) : Instruction;

internal sealed record CallOwnInstruction(MethodWriter Target) : Instruction
{
    public IReadOnlyList<ClrType> TypeArguments { get; init; } = [];
}

internal sealed record CallExternalInstruction(ILOpCode Operation, MethodTarget Target) : Instruction;

internal sealed record SequencePointInstruction(SourceSpan Span, bool Hidden) : Instruction;
