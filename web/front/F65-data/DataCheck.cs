using System.Text;

namespace AgniWeb.Front;

internal sealed record DataResult(string Clean, Refusal? Refusal);

internal static class DataCheck
{
    public static DataResult CheckTaken(ReadOnlyMemory<byte> body, IReadOnlyList<Field> fields) =>
        new(Encoding.UTF8.GetString(body.Span), null);

    public static (string Clean, bool Right, string Detail) CheckGiven(string answer, IReadOnlyList<Field> fields) => (answer, true, "");
}
