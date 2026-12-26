using Agni.Core;
using Agni.Runtime;

namespace Agni.Emit;

internal static class PersonalTableWriter
{
    public static void Write(CodeGenContext context, ProgramWriter writer, ClassWriter main)
    {
        string[] fields = [.. context.Program.DataTypes
            .SelectMany(static type => type.Cases.Select(made => (Type: type, Case: made)))
            .SelectMany(made => made.Case.Fields.Where(static field => field.IsPersonal).Select(field => (made.Type, made.Case, Field: field)))
            .Select(found => (Data: context.Data.GetValueOrDefault(found.Type.GenericDefinition ?? found.Type.Name), found.Case, found.Field))
            .Where(static found => found.Data is { Enclosing: not null })
            .Select(static found => PersonalFields.NameOf([found.Data!.Enclosing.Name, found.Data.Name, .. found.Data.IsChoice ? [found.Case.Name] : Array.Empty<string>()], found.Field.Name))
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
