using System.Globalization;

namespace Agni.Runtime;

public static class CallAnswer
{
    public const long Answered = 0;

    public const long TimedOut = 1;

    public const long Unreachable = 2;

    public const long Status = 3;

    public const long BadAnswer = 4;

    public const long NotSent = 5;

    public static string Make(long kind, string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (kind is < Answered or > NotSent)
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "This is not a kind of call answer.");
        }

        return kind.ToString(CultureInfo.InvariantCulture) + body;
    }

    public static string WithStatus(int status) => Make(Status, status.ToString(CultureInfo.InvariantCulture));

    public static long KindOf(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return answer.Length > 0 && answer[0] is >= '0' and <= '5' ? answer[0] - '0' : NotSent;
    }

    public static long StatusOf(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return KindOf(answer) == Status && long.TryParse(answer.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out long status) ? status : 0;
    }

    public static string BodyOf(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return KindOf(answer) == Answered ? answer[1..] : string.Empty;
    }
}
