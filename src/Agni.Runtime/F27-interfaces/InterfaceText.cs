namespace Agni.Runtime;

public static class InterfaceText
{
    public static string Format(object value) => FormatItem(value, quoteText: false);

    public static string FormatItem(object? value, bool quoteText) => ValueText.Write(value, quoteText);

    public static string Format(object? value, string aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return ValueText.WriteInterface(value, quoteText: false, aliases);
    }

    public static string FormatItem(object? value, bool quoteText, string aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return ValueText.WriteInterface(value, quoteText, aliases);
    }

    internal static string HiddenName(object? value, string aliases) => value switch
    {
        AgniKeeper => ShortName(value.GetType()),
        Delegate => "fn",
        ISequence => "Sequence",
        null => "null",
        _ => ForeignName(value.GetType(), aliases),
    };

    private static string ForeignName(Type type, string aliases)
    {
        if (aliases.Length == 0)
        {
            return ShortName(type);
        }

        for (Type? candidate = type; candidate is not null; candidate = candidate.BaseType)
        {
            if (AliasOf(candidate, aliases) is { } name)
            {
                return name;
            }
        }

        foreach (Type iface in type.GetInterfaces())
        {
            if (AliasOf(iface, aliases) is { } name)
            {
                return name;
            }
        }

        return ShortName(type);
    }

    private static string? AliasOf(Type type, string aliases)
    {
        string? fullName = (type.IsGenericType ? type.GetGenericTypeDefinition() : type).FullName;
        foreach (Range line in aliases.AsSpan().Split('\n'))
        {
            ReadOnlySpan<char> entry = aliases.AsSpan()[line];
            int split = entry.LastIndexOf('=');
            if (split >= 0 && entry[..split].SequenceEqual(fullName))
            {
                return entry[(split + 1)..].ToString();
            }
        }

        return null;
    }

    private static string ShortName(Type type)
    {
        string name = type.Name;
        int arity = name.IndexOf('`', StringComparison.Ordinal);
        return arity < 0 ? name : name[..arity];
    }
}
