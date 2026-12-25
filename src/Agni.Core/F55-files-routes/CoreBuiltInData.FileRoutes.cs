using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreBuiltInData
{
    private static CoreDataType DescribeFileRouteType(AgniType type)
    {
        if (BuiltInTypes.IsFileError(type))
        {
            return new CoreDataType(
                BuiltInTypes.FileErrorName,
                IsChoice: true,
                IsPublic: true,
                [.. BuiltInTypes.FileErrorCases.Select(static (name, index) => new CoreCase(name, index, []))],
                default);
        }

        CaseSymbol made = type.Data!.Cases[0];
        return new CoreDataType(
            type.Name,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(type.Name, 0, [.. made.Fields.Select(static field => new CoreField(field.Name, field.Type == AgniType.IntType ? CoreType.IntType : CoreType.Text))])],
            default);
    }
}
