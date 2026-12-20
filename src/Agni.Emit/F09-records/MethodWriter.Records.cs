using System.Reflection.Metadata;

namespace Agni.Emit;

public sealed partial class MethodWriter
{
    internal void NewData(DataCaseWriter made)
    {
        ArgumentNullException.ThrowIfNull(made);
        Track(made.Fields.Count, 1);
        _instructions.Add(new NewDataInstruction(made));
    }

    internal void IsCase(DataCaseWriter made)
    {
        ArgumentNullException.ThrowIfNull(made);
        Track(1, 1);
        _instructions.Add(new IsCaseInstruction(made));
        Emit(ILOpCode.Ldnull);
        Emit(ILOpCode.Cgt_un);
    }

    internal void LoadField(DataCaseWriter made, int field)
    {
        ArgumentNullException.ThrowIfNull(made);
        ArgumentOutOfRangeException.ThrowIfNegative(field);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(field, made.Fields.Count);
        if (made.Owner.IsChoice)
        {
            Track(1, 1);
            _instructions.Add(new CastCaseInstruction(made));
        }

        Track(1, 1);
        _instructions.Add(new LoadFieldInstruction(made, field));
    }
}
