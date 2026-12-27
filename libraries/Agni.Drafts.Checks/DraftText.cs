using Agni.CheckedText;

namespace Agni.Drafts.Checks;

public sealed class DraftText : ITextLibrary
{
    public string Word => "draft";

    public bool StandsAlone => false;

    public TextAnswer Check(TextQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        return question.Text is "starts with $1" or "ends with $1"
            ? new TextAnswer(question.Text, 1, null)
            : new TextAnswer(string.Empty, 0, new TextProblem("Write starts with $1 or ends with $1", 0, question.Text.Length));
    }

    public IReadOnlyList<TextProblem> CheckSaved(TextQuestion question, string saved) => [];
}
