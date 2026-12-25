namespace Agni.Runtime;

internal static class JsonMessages
{
    public const long LargestNumber = 9_007_199_254_740_991;

    public const string WholeText = "the whole text";

    public const string WholeValue = "the whole value";

    public const string NotJson = "NotJson";

    public const string DoesNotFit = "DoesNotFit";

    public const string TooLarge = "TooLarge";

    public const string Broken = "this is not JSON";

    public const string HalfCharacter = "half a character is not allowed";

    public const string Reserved = "a reserved character is not allowed";

    public const string WholeNumber = "must be a whole number";

    public const string NumberRange = "must be from -9007199254740991 to 9007199254740991";

    public const string NumberAsText = "must be a whole number written as text";

    public const string Number = "must be a number";

    public const string FloatRange = "is too large for a Float";

    public const string Bool = "must be true or false";

    public const string Byte = "must be a whole number from 0 to 255";

    public const string Text = "must be a text";

    public const string List = "must be a list";

    public const string Object = "must be an object";

    public const string ObjectWithKind = "must be an object with a kind";

    public const string Missing = "is missing";

    public const string Twice = "is there twice";

    public const string Unknown = "this field is not known";

    public const string TooDeep = "is nested deeper than 32 levels";

    public const string TooManyFields = "has more than 200 fields";

    public const string WrongMost = "'most:' must be from 1 to 1000000";

    public const string WriteNumber = "is too large for a JSON number; mark the field 'as text'";

    public const string WriteFloat = "is not a number JSON can hold";

    public const string WriteReserved = "holds a reserved character that JSON must not carry";

    public const string WriteHalf = "holds half a character";

    public const string WriteLong = "makes a text that is too long";

    public static string OneOf(IReadOnlyList<string> names) => "must be one of " + string.Join(", ", names);
}
