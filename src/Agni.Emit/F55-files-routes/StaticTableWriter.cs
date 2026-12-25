using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class StaticTableWriter
{
    public const string MethodName = "StaticTable";

    public static void Write(CoreProgram program, ClassWriter type)
    {
        if (program.StaticFiles.Count == 0)
        {
            return;
        }

        MethodWriter table = type.DefineMethod(MethodName, ClrType.AgniText, []);
        table.LoadText(Text(program));
        table.Return();
    }

    public static string Text(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return new WebStaticTable([.. program.StaticFiles.Select(line => line.Shape with { Place = program.Locate(line.Span) })]).Write();
    }
}
