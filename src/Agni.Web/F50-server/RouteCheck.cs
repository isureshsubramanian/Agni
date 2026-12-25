namespace Agni.Web;

public static class RouteCheck
{
    public const string ChangesData = "db.change";

    private static readonly string[] s_methods = ["GET", "POST", "PUT", "DELETE"];

    public static IReadOnlyList<string> Problems(IReadOnlyList<WebRoute> routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        var problems = new List<string>();
        var shapes = new HashSet<string>(StringComparer.Ordinal);
        var numbers = new HashSet<long>();
        foreach (WebRoute route in routes)
        {
            string name = route.Name;
            string[] pieces = WebRoute.PiecesOf(route.Address);
            string shape = route.Method + " " + string.Join('/', pieces.Select(static piece => WebRoute.IsPlaceholder(piece) ? "{}" : piece));
            if (!shapes.Add(shape))
            {
                problems.Add(name + ": another route has the same address");
            }

            if (!numbers.Add(route.Number) || route.Number < 0)
            {
                problems.Add(name + ": every route needs its own number from 0");
            }

            if (route.Access is null)
            {
                problems.Add(name + ": say who may use it");
            }

            if (!s_methods.Contains(route.Method, StringComparer.Ordinal))
            {
                problems.Add(name + ": this method does not exist");
            }

            if (!route.Address.StartsWith('/') || pieces.Any(static piece => piece.Length == 0 || (!WebRoute.IsPlaceholder(piece) && piece.Any(static letter => letter is '{' or '}' or '%' or '?'))))
            {
                problems.Add(name + ": the address must be / or pieces between single slashes");
            }

            if (route.Limits is { } limits && (limits.IsAbove(RouteLimits.Highest) || limits.IsBelowOne()))
            {
                problems.Add(name + ": a limit is above the fixed maximum or below one");
            }

            problems.AddRange(InputProblems(route, pieces));
        }

        return problems;
    }

    public static IReadOnlyList<string> Problems(
        IReadOnlyList<WebRoute> routes,
        IReadOnlyDictionary<string, IReadOnlyList<string>> calls,
        IReadOnlyDictionary<string, string> work,
        IReadOnlySet<string> approved)
    {
        ArgumentNullException.ThrowIfNull(calls);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(approved);
        var problems = new List<string>(Problems(routes));
        foreach (WebRoute route in routes)
        {
            if (route.Access is { Public: true } && !approved.Contains(route.Name))
            {
                problems.Add(route.Name + ": a person must approve this public route");
            }

            if (string.Equals(route.Method, "GET", StringComparison.Ordinal) && work.TryGetValue(route.Name, out string? first) && Reaches(first, calls))
            {
                problems.Add(route.Name + ": a get route cannot change data");
            }
        }

        return problems;
    }

    private static IEnumerable<string> InputProblems(WebRoute route, string[] pieces)
    {
        string name = route.Name;
        IReadOnlyList<RouteInput> inputs = route.AllInputs;
        if (string.Equals(route.Method, "GET", StringComparison.Ordinal) && route.Body != BodyKind.None)
        {
            yield return name + ": get has no body";
        }

        string[] inPath = [.. pieces.Where(WebRoute.IsPlaceholder).Select(static piece => piece[1..^1])];
        string[] inQuery = QueryNames(route.Address);
        foreach (string wanted in inPath)
        {
            if (!inputs.Any(input => input.Place == InputPlace.Path && string.Equals(input.Name, wanted, StringComparison.Ordinal)))
            {
                yield return name + ": the path has {" + wanted + "} but no parameter is called " + wanted;
            }
        }

        foreach (string wanted in inQuery)
        {
            if (!inputs.Any(input => input.Place == InputPlace.Query && string.Equals(input.Name, wanted, StringComparison.Ordinal)))
            {
                yield return name + ": the address has " + wanted + " but no parameter is called " + wanted;
            }
        }

        foreach (RouteInput input in inputs)
        {
            bool placed = input.Place switch
            {
                InputPlace.Path => inPath.Contains(input.Name, StringComparer.Ordinal),
                InputPlace.Query => inQuery.Contains(input.Name, StringComparer.Ordinal),
                InputPlace.Header => input.Name.Length > 0 && input.Name.All(static letter => char.IsAsciiLetterOrDigit(letter) || letter == '-'),
                _ => route.Body != BodyKind.None,
            };
            if (!placed)
            {
                yield return name + ": the parameter " + input.Name + " is not in the address";
            }
        }

        if (inputs.Select(static input => input.Name).Distinct(StringComparer.Ordinal).Count() != inputs.Count)
        {
            yield return name + ": two parameters have the same name";
        }

        int bodies = inputs.Count(static input => input.Place == InputPlace.Body);
        bool needsShape = route.Body is BodyKind.Json or BodyKind.Form;
        if (bodies > 1 || (needsShape && bodies == 0))
        {
            yield return name + ": a body needs exactly one body parameter";
        }

        if (route.Body == BodyKind.Form && inputs.FirstOrDefault(static input => input.Place == InputPlace.Body) is { } form
            && (form.Shape.Record is null || form.Shape.Record.Values.Any(static field => field.Record is not null || field.ListOf is not null)))
        {
            yield return name + ": a form body is one record of plain values";
        }
    }

    private static string[] QueryNames(string address)
    {
        int question = address.IndexOf('?', StringComparison.Ordinal);
        return question < 0 ? [] : [.. address[(question + 1)..].Split('&').Select(static pair => pair.Split('=')[0])];
    }

    private static bool Reaches(string first, IReadOnlyDictionary<string, IReadOnlyList<string>> calls)
    {
        var waiting = new Stack<string>([first]);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (waiting.TryPop(out string? next))
        {
            if (!seen.Add(next))
            {
                continue;
            }

            if (string.Equals(next, ChangesData, StringComparison.Ordinal))
            {
                return true;
            }

            foreach (string called in calls.GetValueOrDefault(next) ?? [])
            {
                waiting.Push(called);
            }
        }

        return false;
    }
}
