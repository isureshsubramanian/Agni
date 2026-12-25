namespace Agni.Runtime;

public static class JsonFieldNames
{
    public const string Kind = "kind";

    public const int MostFields = JsonText.MostFields;

    public static bool CanBeWritten(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return name.Length > 0 && JsonText.Forbidden(name, coded: false) is null;
    }
}
