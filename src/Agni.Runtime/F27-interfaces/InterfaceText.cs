namespace Agni.Runtime;

public static class InterfaceText
{
    public static string Format(object value) => FormatItem(value, quoteText: false);

    public static string FormatItem(object? value, bool quoteText) => value switch
    {
        long whole => AgniText.OfInt(whole),
        double number => AgniText.OfFloat(number),
        byte small => AgniText.OfByte(small),
        bool truth => AgniText.OfBool(truth),
        string text => quoteText ? DataText.Quote(text) : text,
        IAgniData data => FormatData(data),
        TextBoundary.ICollection collection => FormatCollection(collection),
        _ => throw new InvalidOperationException("This value cannot be turned into text."),
    };

    private static string FormatData(IAgniData data)
    {
        Type type = data.GetType();
        string name = type.Name.Split('`')[0];
        string[] fields = [.. TextBoundary.Describe(data)!.Items.Select(item => FormatItem(item, quoteText: true))];
        if (type.Namespace == "Agni.Runtime")
        {
            return name switch
            {
                "AgniNone" => "None",
                "AgniSome" => $"Some({fields[0]})",
                "AgniOk" => $"Ok({string.Join(", ", fields)})",
                "AgniErr" => $"Err({fields[0]})",
                _ => name,
            };
        }

        if (fields.Length == 0)
        {
            return name;
        }

        var parameters = type.GetConstructors().Single().GetParameters();
        return name + "(" + string.Join(", ", fields.Select((field, i) => parameters[i].Name + ": " + field)) + ")";
    }

    private static string FormatCollection(TextBoundary.ICollection collection)
    {
        object?[] items = collection.BoundaryItems();
        Type definition = collection.GetType().GetGenericTypeDefinition();
        string[] fields = [.. items.Select(item => FormatItem(item, quoteText: true))];
        if (definition == typeof(AgniMap<,>))
        {
            return fields.Length == 0 ? "[:]" : "[" + string.Join(", ", fields.Chunk(2).Select(pair => pair[0] + ": " + pair[1])) + "]";
        }

        string list = "[" + string.Join(", ", fields) + "]";
        return definition == typeof(AgniSet<>) ? "Set(" + list + ")" : list;
    }
}
