namespace Agni.CheckedText;

public interface IProjectCheck
{
    Task<ProjectAnswer> CheckAsync(ProjectQuestion question, Action working, CancellationToken cancellationToken);
}

public sealed record ProjectQuestion(IReadOnlyDictionary<string, string> Settings, IReadOnlyList<TextQuestion> Texts, string? Saved);

public sealed record ProjectProblem(string Code, string? Message, int? Text);

public sealed record ProjectAnswer(IReadOnlyList<ProjectProblem> Problems, string? Saved, string Done)
{
    public IReadOnlyList<string> Setup { get; init; } = [];

    public string? Advice { get; init; }
}
