using System.Text;
using System.Text.Json;
using Agni.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Primitives;

namespace Agni.Web;

public sealed class RouteParts
{
    public const string SettingsKey = "settings";

    public const string FilesKey = "files";

    public const string UserKey = "User";

    private const string Null = "null";

    private readonly Action<long, WebCall> _read;
    private readonly Action<long, object?, WebCall> _write;
    private readonly IReadOnlyList<WebInput> _inputs;
    private readonly object? _database;
    private readonly object? _settings;

    internal RouteParts(Action<long, WebCall> read, Action<long, object?, WebCall> write, IReadOnlyList<WebInput> inputs, object? database, object? settings)
    {
        _read = read;
        _write = write;
        _inputs = inputs;
        _database = database;
        _settings = settings;
    }

    internal async Task<object?[]> ReadAsync(WebRoute route, RouteMatch match, RequestAddress address, HttpContext context, RouteLimits limits, Func<string> newUpload, PersonSession? person, ProgramKey? key, CancellationToken cancellationToken)
    {
        string? upload = route.Body == BodyKind.File ? (string?)await BodyReader.ReadAsync(route, null, context, limits, newUpload, cancellationToken).ConfigureAwait(false) : null;
        string? body = upload is null ? await BodyReader.ReadTextAsync(route, context, limits, cancellationToken).ConfigureAwait(false) : null;
        var problems = new List<InputProblem>();
        var texts = new string?[_inputs.Count];
        var values = new object?[_inputs.Count];
        for (int at = 0; at < _inputs.Count; at++)
        {
            WebInput input = _inputs[at];
            switch (input.Source)
            {
                case WebInputSource.Path:
                    texts[at] = Quoted(match.PathValues[input.Key]);
                    break;
                case WebInputSource.Query:
                    texts[at] = One(input, [.. address.Query.Where(pair => string.Equals(pair.Key, input.Key, StringComparison.Ordinal)).Select(static pair => pair.Value)], problems);
                    break;
                case WebInputSource.Header:
                    StringValues header = context.Request.Headers[input.Key];
                    texts[at] = One(input, [.. header.Select(static value => value ?? string.Empty)], problems);
                    break;
                case WebInputSource.Json:
                    texts[at] = body ?? string.Empty;
                    break;
                case WebInputSource.Form:
                    texts[at] = FormText(body ?? string.Empty, problems);
                    break;
                case WebInputSource.Upload:
                    string shown = UploadReading.ShownName(context.Request);
                    texts[at] = UploadReading.Text(shown, FileRoutes.Register(upload!, shown));
                    break;
                case WebInputSource.Service when string.Equals(input.Key, FilesKey, StringComparison.Ordinal):
                    texts[at] = UploadReading.FilesText;
                    break;
                case WebInputSource.Page:
                    texts[at] = PageQuery.Text(route.Compiled?.Limits.Rows ?? PageQuery.UsualRows, address.Query, problems);
                    break;
                case WebInputSource.Service when string.Equals(input.Key, UserKey, StringComparison.Ordinal):
                    texts[at] = person is { Number: { } number } ? Access.AccountJson.User(number, person.Email ?? string.Empty, person.Roles) : throw AccessCheck.NoLogin();
                    break;
                default:
                    values[at] = string.Equals(input.Key, SettingsKey, StringComparison.Ordinal) ? _settings
                        : _database is AgniDatabase database && Changer(person, key) is { } changer ? database.ForUser(changer) : _database;
                    break;
            }
        }

        Refuse(problems);
        var reading = new RouteReading(texts, values, _inputs);
        _read(route.Number, reading);
        Refuse(reading.Problems);
        return values;
    }

    internal WebAnswer Answer(WebRoute route, WebRequestCall call)
    {
        if (!call.Given)
        {
            throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("The handler gave no answer."));
        }

        var reply = new RouteReply();
        _write(route.Number, call.Answer, reply);
        return reply.Answer ?? throw new WebFailureException(500, "unexpected", "Something went wrong", new InvalidOperationException("The route wrote no answer."));
    }

    private static string? Changer(PersonSession? person, ProgramKey? key) =>
        person?.Number is { } number ? number.ToString(System.Globalization.CultureInfo.InvariantCulture) : key?.Changer;

    private static void Refuse(List<InputProblem> problems)
    {
        if (problems.Count > 0)
        {
            throw new WebFailureException(400, "wrong-input", "The input is not right") { Problems = [.. problems.Take(JsonBodyReader.MostProblems)] };
        }
    }

    private static string? One(WebInput input, string[] given, List<InputProblem> problems)
    {
        if (given.Length > 1)
        {
            problems.Add(new InputProblem(FieldName.Shown(input.Key), "is given twice"));
            return null;
        }

        if (given.Length == 0)
        {
            if (!input.IsOptional)
            {
                problems.Add(new InputProblem(FieldName.Shown(input.Key), "is missing"));
            }

            return Null;
        }

        return Quoted(given[0]);
    }

    private static string Quoted(string text) => JsonSerializer.Serialize(text);

    private static string FormText(string text, List<InputProblem> problems)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        if (text.Length > 0)
        {
            foreach (string pair in text.Split('&'))
            {
                if (fields.Count >= FormBodyReader.MostFields)
                {
                    throw new WebFailureException(400, "too-many-fields", "The form has too many fields");
                }

                int equals = pair.IndexOf('=', StringComparison.Ordinal);
                string name = Decode(equals < 0 ? pair : pair[..equals]);
                string value = equals < 0 ? string.Empty : Decode(pair[(equals + 1)..]);
                if (!fields.TryAdd(name, value))
                {
                    problems.Add(new InputProblem(FieldName.Shown(name), "is given twice"));
                }
            }
        }

        using var memory = new MemoryStream();
        using (var json = new Utf8JsonWriter(memory))
        {
            json.WriteStartObject();
            foreach ((string name, string value) in fields)
            {
                json.WriteString(name, value);
            }

            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(memory.ToArray());
    }

    private static string Decode(string text) =>
        PercentText.TryDecode(text, plusIsSpace: true, out string? decoded) ? decoded : throw new WebFailureException(400, "bad-text", "The form is not clear");
}
