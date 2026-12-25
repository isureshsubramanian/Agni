using Agni.Runtime;

namespace Agni.Semantics;

public static class WebValueTypes
{
    public const string SecretName = "Secret";

    public static AgniType Secret { get; } = AgniType.ForWebValue(TypeKind.Secret, SecretName);

    public static AgniType Email { get; } = Checked(WebValueChecks.Email);

    public static AgniType Date { get; } = Checked(WebValueChecks.Date);

    public static AgniType Moment { get; } = Checked(WebValueChecks.Moment);

    public static AgniType FilePath { get; } = Checked(WebValueChecks.FilePath);

    public static AgniType HeaderValue { get; } = Checked(WebValueChecks.HeaderValue);

    public static AgniType SitePath { get; } = Checked(WebValueChecks.SitePath);

    public static AgniType WebAddress { get; } = Checked(WebValueChecks.WebAddress);

    public static IReadOnlyList<AgniType> CheckedTexts { get; } = [Email, Date, Moment, FilePath, HeaderValue, SitePath, WebAddress];

    public static IReadOnlyList<AgniType> All { get; } = [Secret, .. CheckedTexts];

    public static AgniType? Find(string name) => All.FirstOrDefault(type => string.Equals(type.Name, name, StringComparison.Ordinal));

    public static bool IsOrdered(AgniType type) => ReferenceEquals(type, Date) || ReferenceEquals(type, Moment);

    public static bool IsDayOrMoment(AgniType type) => IsOrdered(type);

    public static bool HoldsSecret(AgniType type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return Holds(type, new HashSet<AgniType>(ReferenceEqualityComparer.Instance));
    }

    private static bool Holds(AgniType type, HashSet<AgniType> seen)
    {
        if (type.Kind == TypeKind.Secret)
        {
            return true;
        }

        if (!seen.Add(type))
        {
            return false;
        }

        IEnumerable<AgniType?> parts = new[] { type.Element, type.Key, type.Failure, type.Base }.Concat(type.Parameters);
        if (type.Data is { } data)
        {
            parts = parts.Concat(data.Arguments).Concat(data.Cases.SelectMany(static made => made.Fields).Select(static field => field.Type));
        }

        return parts.OfType<AgniType>().Any(part => Holds(part, seen));
    }

    private static AgniType Checked(string name) => AgniType.ForWebValue(TypeKind.CheckedText, name);
}
