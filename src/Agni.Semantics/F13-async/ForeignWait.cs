using System.Reflection.Metadata;
using Agni.Metadata.Foreign;

namespace Agni.Semantics;

public enum ForeignWait
{
    None,

    Task,

    ValueTask,
}

public static class ForeignWaits
{
    private const string TaskName = "System.Threading.Tasks.Task";
    private const string ValueTaskName = "System.Threading.Tasks.ValueTask";

    public static ForeignWait Of(ForeignType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Unwrap(type).Wait;
    }

    public static ForeignType Result(ForeignType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Unwrap(type).Result;
    }

    private static (ForeignWait Wait, ForeignType Result) Unwrap(ForeignType type)
    {
        var nothing = new PrimitiveType(PrimitiveTypeCode.Void);
        switch (type)
        {
            case NamedType { FullName: TaskName }:
                return (ForeignWait.Task, nothing);
            case NamedType { FullName: ValueTaskName }:
                return (ForeignWait.ValueTask, nothing);
            case GenericInstanceType { Arguments.Length: 1 } generic when generic.Definition.FullName == TaskName + "`1":
                return (ForeignWait.Task, generic.Arguments[0]);
            case GenericInstanceType { Arguments.Length: 1 } generic when generic.Definition.FullName == ValueTaskName + "`1":
                return (ForeignWait.ValueTask, generic.Arguments[0]);
            default:
                return (ForeignWait.None, type);
        }
    }
}
