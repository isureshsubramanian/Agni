namespace Agni.Web;

internal static class FieldName
{
    public static string Shown(string name) =>
        name.Length is > 0 and <= 64 && name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-') ? name : "a field";
}
