using System.Diagnostics.CodeAnalysis;

namespace Agni.Runtime;

public static class InterfaceText
{
    public static string Format(object value) => FormatItem(value, quoteText: false);

    public static string FormatItem(object? value, bool quoteText) => ValueText.Write(value, quoteText);

    public static string FormatOpaque(object? value) =>
        ValueText.WriteInterface(value, quoteText: false, string.Empty, static (item, _) => HiddenName(item));

    [RequiresUnreferencedCode("Formatting foreign aliases needs the implementing types' interface metadata.")]
    public static string Format(object? value, string aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return ValueText.WriteInterface(value, quoteText: false, aliases, ForeignAlias);
    }

    [RequiresUnreferencedCode("Formatting foreign aliases needs the implementing types' interface metadata.")]
    public static string FormatItem(object? value, bool quoteText, string aliases)
    {
        ArgumentNullException.ThrowIfNull(aliases);
        return ValueText.WriteInterface(value, quoteText, aliases, ForeignAlias);
    }

    private static string HiddenName(object? value) => value switch
    {
        AgniKeeper => ShortName(value.GetType()),
        Delegate => "fn",
        ISequence => "Sequence",
        null => "null",
        _ => ShortName(value.GetType()),
    };

    [RequiresUnreferencedCode("Formatting foreign aliases needs the implementing types' interface metadata.")]
    private static string ForeignAlias(object? value, string aliases)
    {
        return value is null or AgniKeeper or Delegate or ISequence
            ? HiddenName(value)
            : ForeignName(value.GetType(), aliases);
    }

    [RequiresUnreferencedCode("Formatting foreign aliases needs the implementing types' interface metadata.")]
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
