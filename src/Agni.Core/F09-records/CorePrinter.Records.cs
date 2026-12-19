using System.Globalization;
using System.Text;

namespace Agni.Core;

public static partial class CorePrinter
{
    public static string Print(CoreDataType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        var text = new StringBuilder();
        text.Append(type.IsChoice ? "choice " : "record ").Append(type.Name).Append('\n');
        foreach (CoreCase made in type.Cases)
        {
            text.Append("  case ").Append(made.Name).Append('(')
                .AppendJoin(", ", made.Fields.Select(f => f.Name + ": " + f.Type))
                .Append(")\n");
        }

        return text.ToString();
    }

    private static void DataTypes(StringBuilder text, CoreProgram program)
    {
        foreach (CoreDataType type in program.DataTypes)
        {
            text.Append(Print(type)).Append('\n');
        }
    }

    private static bool DataExpression(StringBuilder text, CoreExpression expression)
    {
        switch (expression)
        {
            case CoreConstruct made:
                text.Append("(make ").Append(made.Type.Name).Append('.').Append(made.Case);
                foreach (CoreExpression field in made.Fields)
                {
                    text.Append(' ');
                    Expression(text, field);
                }

                text.Append(')');
                return true;
            case CoreIsCase test:
                text.Append("(is ").Append(test.Case).Append(' ');
                Expression(text, test.Value);
                text.Append(')');
                return true;
            case CoreGetField read:
                text.Append("(field ").Append(read.Case).Append('.').Append(read.Field.ToString(CultureInfo.InvariantCulture)).Append(' ');
                Expression(text, read.Value);
                text.Append(')');
                return true;
            default:
                return false;
        }
    }
}
