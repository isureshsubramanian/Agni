using Agni.Semantics;

namespace Agni.Core;

public static partial class CoreBuiltInData
{
    private static CoreDataType DescribeCallError() =>
        new(
            BuiltInTypes.CallErrorName,
            IsChoice: true,
            IsPublic: true,
            [.. BuiltInTypes.CallErrorCases.Select(static (name, index) => new CoreCase(
                name,
                index,
                string.Equals(name, BuiltInTypes.StatusCase, StringComparison.Ordinal) ? [new CoreField(BuiltInTypes.StatusField, CoreType.IntType)] : []))],
            default);
}
