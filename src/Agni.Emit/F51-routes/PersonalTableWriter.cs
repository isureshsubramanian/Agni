using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class PersonalTableWriter
{
    public static void Write(CodeGenContext context, ProgramWriter writer, ClassWriter main)
    {
        string[] fields = [.. context.Program.DataTypes
            .SelectMany(static type => type.Cases)
            .SelectMany(static made => made.Fields.Where(static field => field.IsPersonal).Select(field => made.Name + "." + field.Name))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
        if (fields.Length == 0)
        {
            return;
        }

        ClassWriter type = writer.DefineStaticClass(writer.RootNamespace, PersonalFields.ClassName, main.Document!);
        MethodWriter method = type.DefineMethod(PersonalFields.MethodName, ClrType.AgniText, []);
        method.LoadText(string.Join('\n', fields));
        method.Return();
    }
}
