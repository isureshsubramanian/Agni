namespace Agni.Diagnostics;

public enum Severity
{
    Error,

    Warning,

    Note,
}

public sealed record SourceLocation
{
    public SourceLocation(SourceFile file, TextSpan span)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (!file.Contains(span))
        {
            throw new ArgumentOutOfRangeException(nameof(span), $"Span {span} is past the end of {file.Path}.");
        }

        File = file;
        Span = span;
    }

    public SourceFile File { get; }

    public TextSpan Span { get; }

    public LinePosition Start => File.GetPosition(Span.Start);

    public LinePosition End => File.GetPosition(Span.End);
}

public sealed record RelatedLocation
{
    public RelatedLocation(SourceLocation location, string label)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        Location = location;
        Label = label;
    }

    public SourceLocation Location { get; }

    public string Label { get; }
}

public sealed record TextEdit
{
    public TextEdit(SourceLocation location, string replacement)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(replacement);
        Location = location;
        Replacement = replacement;
    }

    public SourceLocation Location { get; }

    public string Replacement { get; }
}

public sealed record SuggestedFix
{
    public SuggestedFix(string title, IReadOnlyList<TextEdit> edits, bool isMachineSafe)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentNullException.ThrowIfNull(edits);
        if (edits.Count == 0)
        {
            throw new ArgumentException("A fix needs at least one edit.", nameof(edits));
        }

        Title = title;
        Edits = [.. edits];
        IsMachineSafe = isMachineSafe;
    }

    public string Title { get; }

    public IReadOnlyList<TextEdit> Edits { get; }

    public bool IsMachineSafe { get; }
}

public sealed record Diagnostic
{
    public Diagnostic(
        string code,
        Severity severity,
        string message,
        SourceLocation location,
        IReadOnlyList<RelatedLocation>? related = null,
        IReadOnlyList<SuggestedFix>? fixes = null)
    {
        ArgumentNullException.ThrowIfNull(code);
        if (!DiagnosticCodes.IsWellFormed(code))
        {
            throw new ArgumentException($"'{code}' is not a diagnostic code; codes are AGNI followed by four digits.", nameof(code));
        }

        if (!Enum.IsDefined(severity))
        {
            throw new ArgumentOutOfRangeException(nameof(severity));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentNullException.ThrowIfNull(location);
        Code = code;
        Severity = severity;
        Message = message;
        Location = location;
        Related = related is null ? [] : [.. related];
        Fixes = fixes is null ? [] : [.. fixes];
    }

    public string Code { get; }

    public Severity Severity { get; }

    public string Message { get; }

    public SourceLocation Location { get; }

    public bool HasPosition { get; init; } = true;

    public IReadOnlyList<RelatedLocation> Related { get; }

    public IReadOnlyList<SuggestedFix> Fixes { get; }
}
