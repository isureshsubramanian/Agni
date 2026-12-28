using System.Text;
using Agni.Semantics;

namespace Agni.Core;

public static class CoreHandleNames
{
    public const string BadRow = "BadRow";

    public const string NotInterpreted = "The reference interpreter does not run calls of a library that keeps data, so this part of the program was not run.";
}

public static partial class CoreBuiltInData
{
    internal const int LibraryErrorMessage = 1;

    private static bool IsLibraryError(AgniType type) =>
        type.IsHandleError;

    private static CoreDataType DescribeLibraryError(string name, string caseName) =>
        new(
            name,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(caseName, 0, [new CoreField(BuiltInTypes.LibraryErrorKindField, CoreType.Text), new CoreField(BuiltInTypes.LibraryErrorMessageField, CoreType.Text)])],
            default)
        { Origin = CoreDataOrigin.LibraryError };
}

public static partial class CorePrinter
{
    private static bool HandleExpression(StringBuilder text, CoreExpression expression)
    {
        IReadOnlyList<CoreExpression> parts;
        switch (expression)
        {
            case CoreHandleCall call:
                text.Append("(library-call ").Append(call.Package is null ? string.Empty : call.Package + ".").Append(call.Function ?? call.Action.ToString());
                if (call.Command is { } command)
                {
                    text.Append(' ');
                    Expression(text, new CoreConstant(CoreType.Text, command.Written, call.Span));
                }

                if (call.Fields.Count > 0)
                {
                    text.Append(" [").AppendJoin(", ", call.Fields.Select(static f => f.Name + ":" + f.Type)).Append(']');
                }

                parts = call.Parts;
                break;
            case CoreHandleValue value:
                text.Append("(library ").Append(value.Part).Append(value.Function is null ? string.Empty : " " + value.Function);
                parts = value.Arguments;
                break;
            default:
                return false;
        }

        foreach (CoreExpression part in parts)
        {
            text.Append(' ');
            Expression(text, part);
        }

        text.Append(')');
        return true;
    }
}
