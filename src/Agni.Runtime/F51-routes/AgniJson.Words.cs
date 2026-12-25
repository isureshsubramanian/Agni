namespace Agni.Runtime;

public static partial class AgniJson
{
    public static long ReadIntWord(JsonInput input) => Of(input).ReadIntWord();

    public static double ReadFloatWord(JsonInput input) => Of(input).ReadFloatWord();

    public static bool ReadBoolWord(JsonInput input) => Of(input).ReadBoolWord();
}
