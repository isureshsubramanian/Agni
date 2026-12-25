using Agni.Runtime;

namespace Agni.Core;

internal sealed partial class CoreMachine
{
    private void WriteLog(object?[] values)
    {
        if (ReferenceEquals(_output, TextWriter.Null))
        {
            return;
        }

        ProgramLog.Write((string)values[0]!, [.. values.Skip(1).Select(static value => (string)value!)]);
    }
}
