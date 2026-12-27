namespace Agni.CheckedText;

public interface ITextLibrary
{
    string Word { get; }

    bool StandsAlone { get; }

    TextAnswer Check(TextQuestion question);

    IReadOnlyList<TextProblem> CheckSaved(TextQuestion question, string saved);
}

public sealed record TextQuestion(string Text, string Function, IReadOnlyList<string> Values, IReadOnlyList<TextField>? Fields, IReadOnlyDictionary<string, string> Settings);

public sealed record TextField(string Name, string Type);

public sealed record TextProblem(string Message, int Offset, int Length)
{
    public string Kind { get; init; } = string.Empty;
}

public sealed record TextAnswer(string Sent, int Values, TextProblem? Problem)
{
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Notes { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
}
