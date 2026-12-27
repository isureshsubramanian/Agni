namespace Agni.Runtime;

public static class AgniJson
{
    public static JsonInput Open(string text, long most, bool ignoreUnknown) => Open(text, most, ignoreUnknown, default);

    public static JsonInput Open(string text, long most, bool ignoreUnknown, SourceLocation location) =>
        new(text, most, ignoreUnknown, location);

    public static long Failures(JsonInput input) => Of(input).Failures;

    public static bool IsGood(JsonInput input, long before) => Of(input).IsGood(before);

    public static bool Finish(JsonInput input) => Of(input).Finish();

    public static void Report(JsonInput input, string message) => Of(input).Report(message);

    public static string ErrorKind(JsonInput input) => Of(input).ErrorKind;

    public static long ErrorCount(JsonInput input) => Of(input).Problems.Count;

    public static string ErrorPlace(JsonInput input, long index) => Of(input).Problems[(int)index].Place;

    public static string ErrorMessage(JsonInput input, long index) => Of(input).Problems[(int)index].Message;

    public static bool IsNull(JsonInput input) => Of(input).IsNull;

    public static long ReadInt(JsonInput input) => Of(input).ReadInt();

    public static long ReadIntText(JsonInput input) => Of(input).ReadIntText();

    public static double ReadFloat(JsonInput input) => Of(input).ReadFloat();

    public static bool ReadBool(JsonInput input) => Of(input).ReadBool();

    public static byte ReadByte(JsonInput input) => Of(input).ReadByte();

    public static string ReadText(JsonInput input) => Of(input).ReadText();

    public static bool BeginList(JsonInput input) => Of(input).BeginList();

    public static bool NextItem(JsonInput input) => Of(input).NextItem();

    public static bool BeginMap(JsonInput input) => Of(input).BeginMap();

    public static bool NextEntry(JsonInput input) => Of(input).NextEntry();

    public static string EntryKey(JsonInput input) => Of(input).EntryKey;

    public static bool BeginRecord(JsonInput input, string fields) => Of(input).BeginRecord(fields);

    public static long NextField(JsonInput input) => Of(input).NextField();

    public static long ReadName(JsonInput input, string names) => Of(input).ReadName(names);

    public static long FindKind(JsonInput input, string names) => Of(input).FindKind(names);

    public static JsonOutput Start() => Start(default);

    public static JsonOutput Start(SourceLocation location) => new(location);

    public static bool Written(JsonOutput output) => Of(output).Problem is null;

    public static string WrittenText(JsonOutput output) => Of(output).Text;

    public static string WritePlace(JsonOutput output) => Of(output).Place;

    public static string WriteMessage(JsonOutput output) => Of(output).Problem ?? string.Empty;

    public static void WriteInt(JsonOutput output, long value) => Of(output).WriteInt(value);

    public static void WriteIntText(JsonOutput output, long value) => Of(output).WriteIntText(value);

    public static void WriteFloat(JsonOutput output, double value) => Of(output).WriteFloat(value);

    public static void WriteBool(JsonOutput output, bool value) => Of(output).Add(value ? "true" : "false");

    public static void WriteByte(JsonOutput output, byte value) => Of(output).WriteInt(value);

    public static void WriteText(JsonOutput output, string value) => Of(output).WriteText(value);

    public static void WriteNull(JsonOutput output) => Of(output).Add("null");

    public static bool OpenList(JsonOutput output) => Of(output).OpenList();

    public static bool OpenObject(JsonOutput output, string kind) => Of(output).OpenObject(kind);

    public static bool Item(JsonOutput output) => Of(output).Item();

    public static void Field(JsonOutput output, string name) => Of(output).Field(name);

    public static bool Entry(JsonOutput output, string key) => Of(output).Entry(key);

    public static void Close(JsonOutput output) => Of(output).Close();

    private static JsonInput Of(JsonInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        return input;
    }

    private static JsonOutput Of(JsonOutput output)
    {
        ArgumentNullException.ThrowIfNull(output);
        return output;
    }
}
