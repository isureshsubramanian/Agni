using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Core;

public static class CoreJson
{
    public const string Prefix = "$json$";

    private const string OperationPrefix = "Json";

    public static bool IsUsed(CoreProgram program)
    {
        ArgumentNullException.ThrowIfNull(program);
        return program.Functions.Any(static f => f.Name.StartsWith(Prefix, StringComparison.Ordinal));
    }

    public static bool Has(CoreOperation operation) => operation >= CoreOperation.JsonOpen;

    public static string Method(CoreOperation operation) => operation.ToString()[OperationPrefix.Length..];

    public static int ArgumentCount(CoreOperation operation) => operation switch
    {
        CoreOperation.JsonStart => 0,
        CoreOperation.JsonOpen => 3,
        CoreOperation.JsonIsGood or CoreOperation.JsonReport or CoreOperation.JsonErrorPlace or CoreOperation.JsonErrorMessage or CoreOperation.JsonBeginRecord
            or CoreOperation.JsonReadName or CoreOperation.JsonFindKind or CoreOperation.JsonWriteInt or CoreOperation.JsonWriteIntText
            or CoreOperation.JsonWriteFloat or CoreOperation.JsonWriteBool or CoreOperation.JsonWriteByte or CoreOperation.JsonWriteText
            or CoreOperation.JsonOpenObject or CoreOperation.JsonField or CoreOperation.JsonEntry => 2,
        _ => 1,
    };
}

public static partial class CoreBuiltInData
{
    public static CoreType JsonErrorType { get; } = CoreType.Data(CoreTypeKind.Record, JsonTypes.ErrorName);

    public static CoreType JsonProblemType { get; } = CoreType.Data(CoreTypeKind.Record, JsonTypes.ProblemName);

    public static bool IsJson(CoreType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return type.Kind == CoreTypeKind.Record && type.Name is JsonTypes.ErrorName or JsonTypes.ProblemName;
    }

    private static CoreDataType DescribeJson(AgniType type, CoreNames names) =>
        new(
            type.Name,
            IsChoice: false,
            IsPublic: true,
            [new CoreCase(type.Name, 0, [.. type.Data!.Cases[0].Fields.Select(f => new CoreField(f.Name, names.TypeOf(f.Type)))])],
            default)
        { Origin = CoreDataOrigin.Json };
}

internal sealed partial class CoreMachine
{
    private static object? ApplyJson(CoreOperation operation, object?[] a)
    {
        if (operation == CoreOperation.JsonOpen)
        {
            return AgniJson.Open((string)a[0]!, (long)a[1]!, (bool)a[2]!);
        }

        if (operation == CoreOperation.JsonStart)
        {
            return AgniJson.Start();
        }

        return a[0] is JsonInput input ? Read(operation, input, a) : Write(operation, (JsonOutput)a[0]!, a);
    }

    private static object? Read(CoreOperation operation, JsonInput input, object?[] a)
    {
        switch (operation)
        {
            case CoreOperation.JsonFailures:
                return AgniJson.Failures(input);
            case CoreOperation.JsonIsGood:
                return AgniJson.IsGood(input, (long)a[1]!);
            case CoreOperation.JsonFinish:
                return AgniJson.Finish(input);
            case CoreOperation.JsonReport:
                AgniJson.Report(input, (string)a[1]!);
                return null;
            case CoreOperation.JsonErrorKind:
                return AgniJson.ErrorKind(input);
            case CoreOperation.JsonErrorCount:
                return AgniJson.ErrorCount(input);
            case CoreOperation.JsonErrorPlace:
                return AgniJson.ErrorPlace(input, (long)a[1]!);
            case CoreOperation.JsonErrorMessage:
                return AgniJson.ErrorMessage(input, (long)a[1]!);
            case CoreOperation.JsonIsNull:
                return AgniJson.IsNull(input);
            case CoreOperation.JsonReadInt:
                return AgniJson.ReadInt(input);
            case CoreOperation.JsonReadIntText:
                return AgniJson.ReadIntText(input);
            case CoreOperation.JsonReadFloat:
                return AgniJson.ReadFloat(input);
            case CoreOperation.JsonReadBool:
                return AgniJson.ReadBool(input);
            case CoreOperation.JsonReadByte:
                return AgniJson.ReadByte(input);
            case CoreOperation.JsonReadText:
                return AgniJson.ReadText(input);
            case CoreOperation.JsonReadIntWord:
                return AgniJson.ReadIntWord(input);
            case CoreOperation.JsonReadFloatWord:
                return AgniJson.ReadFloatWord(input);
            case CoreOperation.JsonReadBoolWord:
                return AgniJson.ReadBoolWord(input);
            case CoreOperation.JsonBeginList:
                return AgniJson.BeginList(input);
            case CoreOperation.JsonNextItem:
                return AgniJson.NextItem(input);
            case CoreOperation.JsonBeginMap:
                return AgniJson.BeginMap(input);
            case CoreOperation.JsonNextEntry:
                return AgniJson.NextEntry(input);
            case CoreOperation.JsonEntryKey:
                return AgniJson.EntryKey(input);
            case CoreOperation.JsonBeginRecord:
                return AgniJson.BeginRecord(input, (string)a[1]!);
            case CoreOperation.JsonNextField:
                return AgniJson.NextField(input);
            case CoreOperation.JsonReadName:
                return AgniJson.ReadName(input, (string)a[1]!);
            case CoreOperation.JsonFindKind:
                return AgniJson.FindKind(input, (string)a[1]!);
            default:
                throw new InvalidOperationException("The interpreter does not know the JSON step " + operation + ".");
        }
    }

    private static object? Write(CoreOperation operation, JsonOutput output, object?[] a)
    {
        switch (operation)
        {
            case CoreOperation.JsonWritten:
                return AgniJson.Written(output);
            case CoreOperation.JsonWrittenText:
                return AgniJson.WrittenText(output);
            case CoreOperation.JsonWritePlace:
                return AgniJson.WritePlace(output);
            case CoreOperation.JsonWriteMessage:
                return AgniJson.WriteMessage(output);
            case CoreOperation.JsonOpenList:
                return AgniJson.OpenList(output);
            case CoreOperation.JsonOpenObject:
                return AgniJson.OpenObject(output, (string)a[1]!);
            case CoreOperation.JsonItem:
                return AgniJson.Item(output);
            case CoreOperation.JsonEntry:
                return AgniJson.Entry(output, (string)a[1]!);
            case CoreOperation.JsonWriteInt:
                AgniJson.WriteInt(output, (long)a[1]!);
                return null;
            case CoreOperation.JsonWriteIntText:
                AgniJson.WriteIntText(output, (long)a[1]!);
                return null;
            case CoreOperation.JsonWriteFloat:
                AgniJson.WriteFloat(output, (double)a[1]!);
                return null;
            case CoreOperation.JsonWriteBool:
                AgniJson.WriteBool(output, (bool)a[1]!);
                return null;
            case CoreOperation.JsonWriteByte:
                AgniJson.WriteByte(output, (byte)a[1]!);
                return null;
            case CoreOperation.JsonWriteText:
                AgniJson.WriteText(output, (string)a[1]!);
                return null;
            case CoreOperation.JsonWriteNull:
                AgniJson.WriteNull(output);
                return null;
            case CoreOperation.JsonField:
                AgniJson.Field(output, (string)a[1]!);
                return null;
            case CoreOperation.JsonClose:
                AgniJson.Close(output);
                return null;
            default:
                throw new InvalidOperationException("The interpreter does not know the JSON step " + operation + ".");
        }
    }
}
