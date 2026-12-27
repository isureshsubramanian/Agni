using System.Globalization;
using Agni.CheckedText;

namespace Agni.Days.Checks;

public sealed class DayText : ITextLibrary
{
    public string Word => "day";

    public bool StandsAlone => true;

    public TextAnswer Check(TextQuestion question)
    {
        ArgumentNullException.ThrowIfNull(question);
        string text = question.Text;
        return text switch
        {
            "throw" => throw new InvalidOperationException("the library broke"),
            "hang" => Hang(),
            "outside" => new TextAnswer(string.Empty, 0, new TextProblem("bad\u001b[31m place", -5, int.MaxValue)),
            _ when DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) => new TextAnswer(text, 0, null),
            _ => new TextAnswer(string.Empty, 0, new TextProblem($"There is no day {text}. Write an existing day, as in 2028-02-29", 0, text.Length)),
        };
    }

    public IReadOnlyList<TextProblem> CheckSaved(TextQuestion question, string saved) => [];

    private static TextAnswer Hang()
    {
        Thread.Sleep(Timeout.Infinite);
        return new TextAnswer(string.Empty, 0, null);
    }
}
