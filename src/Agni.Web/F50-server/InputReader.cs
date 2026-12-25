using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Agni.Web;

internal static class InputReader
{
    public static object?[] Read(WebRoute route, RouteMatch match, RequestAddress address, IHeaderDictionary headers)
    {
        IReadOnlyList<RouteInput> inputs = route.AllInputs;
        var values = new object?[inputs.Count];
        var problems = new List<InputProblem>();
        for (int at = 0; at < inputs.Count; at++)
        {
            RouteInput input = inputs[at];
            switch (input.Place)
            {
                case InputPlace.Path:
                    values[at] = ValueReader.Read(input.Shape, match.PathValues[input.Name], input.Name, problems);
                    break;
                case InputPlace.Query:
                    string[] given = [.. address.Query.Where(pair => string.Equals(pair.Key, input.Name, StringComparison.Ordinal)).Select(static pair => pair.Value)];
                    values[at] = One(input, given, problems);
                    break;
                case InputPlace.Header:
                    StringValues header = headers[input.Name];
                    values[at] = One(input, [.. header.Select(static value => value ?? string.Empty)], problems);
                    break;
                default:
                    break;
            }
        }

        if (problems.Count > 0)
        {
            throw new WebFailureException(400, "wrong-input", "The input is not right") { Problems = problems };
        }

        return values;
    }

    public static int BodyIndex(WebRoute route)
    {
        IReadOnlyList<RouteInput> inputs = route.AllInputs;
        for (int at = 0; at < inputs.Count; at++)
        {
            if (inputs[at].Place == InputPlace.Body)
            {
                return at;
            }
        }

        return -1;
    }

    private static object? One(RouteInput input, string[] given, List<InputProblem> problems)
    {
        if (given.Length > 1)
        {
            return ValueReader.Bad(problems, input.Name, "is given twice");
        }

        if (given.Length == 0)
        {
            return input.Shape.Optional ? null : ValueReader.Bad(problems, input.Name, "is missing");
        }

        return ValueReader.Read(input.Shape, given[0], input.Name, problems);
    }
}
