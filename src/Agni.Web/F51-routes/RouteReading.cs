using Agni.Runtime;

namespace Agni.Web;

internal sealed class RouteReading(string?[] texts, object?[] values, IReadOnlyList<WebInput> inputs) : WebCall
{
    private const string BodyPlace = "body";

    private const string WholeText = "the whole text";

    private const string WholeValue = "the whole value";

    public List<InputProblem> Problems { get; } = [];

    public override object? Input(int parameter) => values[parameter];

    public override void Give(object? answer) => throw new InvalidOperationException("Reading the inputs gives no answer.");

    public override string Text(int parameter) => texts[parameter] ?? throw new InvalidOperationException("This input has no text.");

    public override void Check(int parameter, object? read)
    {
        if (read is not ISharedParts parts || read.GetType() is not { IsGenericType: true } type)
        {
            throw new InvalidOperationException("Reading an input gave no result.");
        }

        object? part = parts.SharedParts()[0];
        if (type.GetGenericTypeDefinition() == typeof(AgniOk<,>))
        {
            values[parameter] = part;
            return;
        }

        WebInput input = inputs[parameter];
        bool body = input.Source is WebInputSource.Json or WebInputSource.Form;
        if (part is not JsonError error)
        {
            Problems.Add(new InputProblem(body ? BodyPlace : FieldName.Shown(input.Key), "is not right"));
            return;
        }

        for (int at = 0; at < error.Problems.Length; at++)
        {
            JsonProblem problem = error.Problems.ItemAt(at);
            Problems.Add(new InputProblem(Place(problem.Place, body ? null : input.Key), problem.Message));
        }
    }

    private static string Place(string place, string? key)
    {
        bool whole = place is WholeText or WholeValue;
        if (key is not null)
        {
            return FieldName.Shown(key) + (whole ? string.Empty : "." + Shown(place));
        }

        return whole ? BodyPlace : Shown(place);
    }

    private static string Shown(string place) =>
        place.Length is > 0 and <= 200 && place.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter is '_' or '-' or '.' or '[' or ']' or ' ' or ',') ? place : "a field";
}
