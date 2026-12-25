namespace Agni.Lock;

public sealed class OpenKind
{
    private readonly Func<string, bool> _validSubject;

    private OpenKind(string name, string subjectField, bool needsFunction, Func<string, bool> validSubject)
    {
        Name = name;
        SubjectField = subjectField;
        NeedsFunction = needsFunction;
        _validSubject = validSubject;
    }

    public static OpenKind PublicRoute { get; } = new("public route", "route", needsFunction: true, RouteShape.IsValid);

    public static OpenKind SharedTable { get; } = new("shared table", "table", needsFunction: false, SharedLines.IsTableName);

    public static OpenKind PublicFiles { get; } = new("public files", "files", needsFunction: true, StaticShape.IsValid);

    public static IReadOnlyList<OpenKind> All { get; } = [PublicRoute, SharedTable, PublicFiles];

    public string Name { get; }

    public string SubjectField { get; }

    public bool NeedsFunction { get; }

    public static OpenKind? Find(string? name) => All.FirstOrDefault(kind => string.Equals(kind.Name, name, StringComparison.Ordinal));

    public bool IsValidSubject(string subject) => _validSubject(subject);
}
