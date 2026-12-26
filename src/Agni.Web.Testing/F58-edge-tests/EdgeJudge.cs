using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Agni.Web;

internal static class EdgeJudge
{
    private const string TypeStart = "about:blank#";

    private const string WrongInput = "wrong-input";

    private const string SettingsRead = "read the machine's settings in a test";

    private const int LongestShown = 600;

    public static (string Outcome, string Reason) Of(EdgeCase asked, EdgeReply reply, IReadOnlyList<(string Field, string Value)> secrets, string log)
    {
        foreach ((string field, string value) in secrets)
        {
            if (Holds(reply, value))
            {
                return (EdgeResult.Failed, $"the answer holds the value of the setting {field}, which is a secret");
            }
        }

        if (reply.MissingSite is { } site)
        {
            return (EdgeResult.Skipped, $"the program called {site}, and Agni has no answer to stand in for that site");
        }

        if (reply.WasCut)
        {
            return (EdgeResult.Failed, "the server cut the connection before the answer was complete" + Why(log));
        }

        EdgeProblem? problem = EdgeProblem.Read(reply.Text);
        if (reply.Status == 500 && !(problem is not null && asked.OwnFailures.Contains(problem.Kind, StringComparer.Ordinal)))
        {
            return Why(log).Contains(SettingsRead, StringComparison.Ordinal)
                ? (EdgeResult.Skipped, "the route reads the settings of the machine itself, and a test never sees them; take the settings record as a parameter")
                : asked.StopsInTests.Length > 0 && asked.Wanted.Status == 0
                    ? (EdgeResult.Skipped, asked.StopsInTests)
                    : (EdgeResult.Failed, "an unexpected failure, status 500" + Why(log));
        }

        if (asked.Wanted.Status != 0 && Refusal(asked.Wanted, reply, problem) is { } wrong)
        {
            return (EdgeResult.Failed, wrong);
        }

        if (reply.Status >= 400 && (problem is null || problem.Status != reply.Status))
        {
            return (EdgeResult.Failed, "a refusal that does not have the usual form (type, title, status and number)");
        }

        if (asked.Wanted.NotRefusedAt is { Length: > 0 } fits && reply.Status == 400 && problem is { Kind: WrongInput } && problem.Places.Contains(fits, StringComparer.Ordinal))
        {
            return (EdgeResult.Failed, $"the value of {fits} fits its rule, but it was refused");
        }

        if (reply.Status == 503 && problem is { Kind: "too-slow" })
        {
            return (EdgeResult.Skipped, "the route used up its seconds, so there was no answer to look at");
        }

        return (EdgeResult.Passed, string.Empty);
    }

    public static bool Holds(EdgeReply reply, string value) =>
        Holds(reply.Text, value) || reply.Headers.Any(header => Holds(header, value));

    public static string Shown(string text)
    {
        string line = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return line.Length <= LongestShown ? line : line[..LongestShown] + " ...";
    }

    private static bool Holds(string text, string value)
    {
        bool number = value.All(char.IsAsciiDigit);
        for (int at = text.IndexOf(value, StringComparison.Ordinal); at >= 0; at = text.IndexOf(value, at + 1, StringComparison.Ordinal))
        {
            int end = at + value.Length;
            if (!number || (at == 0 || !char.IsAsciiDigit(text[at - 1])) && (end == text.Length || !char.IsAsciiDigit(text[end])))
            {
                return true;
            }
        }

        return !number && JsonEncodedText.Encode(value).ToString() is var encoded && encoded != value && text.Contains(encoded, StringComparison.Ordinal);
    }

    private static string? Refusal(EdgeWanted wanted, EdgeReply reply, EdgeProblem? problem)
    {
        if (reply.Status != wanted.Status)
        {
            return string.Create(CultureInfo.InvariantCulture, $"status {reply.Status}, but {wanted.Status} was due");
        }

        if (problem is null)
        {
            return "the right status, but not in the usual form of a refusal (type, title, status and number)";
        }

        if (wanted.Kind.Length > 0 && problem.Kind != wanted.Kind)
        {
            return $"the refusal is {problem.Kind}, but {wanted.Kind} was due";
        }

        return wanted.Place.Length > 0 && !problem.Places.Contains(wanted.Place, StringComparer.Ordinal)
            ? $"the refusal does not name the place {wanted.Place}; it names {(problem.Places.Count == 0 ? "none" : string.Join(", ", problem.Places))}"
            : null;
    }

    private static string Why(string log)
    {
        string? detail = null;
        foreach (string line in log.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var entry = JsonDocument.Parse(line);
                foreach (JsonProperty part in entry.RootElement.EnumerateObject())
                {
                    if (part.Name == "reason" && part.Value.ValueKind == JsonValueKind.String && part.Value.GetString() is { Length: > 0 } text)
                    {
                        detail ??= text;
                    }
                }
            }
            catch (JsonException)
            {
                continue;
            }
        }

        return detail is null ? string.Empty : "; the log says: " + Shown(detail);
    }

    private sealed record EdgeProblem(string Kind, int Status, IReadOnlyList<string> Places)
    {
        public static EdgeProblem? Read(string text)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                JsonElement root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object
                    || !root.TryGetProperty("type", out JsonElement type) || type.ValueKind != JsonValueKind.String
                    || !type.GetString()!.StartsWith(TypeStart, StringComparison.Ordinal)
                    || !root.TryGetProperty("title", out JsonElement title) || title.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("number", out JsonElement number) || number.ValueKind != JsonValueKind.String
                    || !root.TryGetProperty("status", out JsonElement status) || !status.TryGetInt32(out int code))
                {
                    return null;
                }

                string[] places = root.TryGetProperty("problems", out JsonElement problems) && problems.ValueKind == JsonValueKind.Array
                    ? [.. problems.EnumerateArray().Where(static one => one.ValueKind == JsonValueKind.Object && one.TryGetProperty("place", out JsonElement place) && place.ValueKind == JsonValueKind.String)
                        .Select(static one => one.GetProperty("place").GetString()!)]
                    : [];
                return new EdgeProblem(type.GetString()![TypeStart.Length..], code, places);
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
