namespace Agni.Lock;

public sealed class OpenKind
{
    private readonly Func<string, bool> _validSubject;

    private OpenKind(string name, string subjectField, Func<string, bool> validSubject)
    {
        Name = name;
        SubjectField = subjectField;
        _validSubject = validSubject;
    }

    public static OpenKind PublicRoute { get; } = new("public route", "route", RouteShape.IsValid);

    public static IReadOnlyList<OpenKind> All { get; } = [PublicRoute];

    public string Name { get; }

    public string SubjectField { get; }

    public static OpenKind? Find(string? name) => All.FirstOrDefault(kind => string.Equals(kind.Name, name, StringComparison.Ordinal));

    public bool IsValidSubject(string subject) => _validSubject(subject);
}
