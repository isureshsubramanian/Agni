namespace Agni.Runtime;

public static class InterfaceText
{
    public static string Format(object value) => FormatItem(value, quoteText: false);

    public static string FormatItem(object? value, bool quoteText) => ValueText.Write(value, quoteText);
}
