using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web.Access;

namespace Agni.Cli;

internal sealed record OpenApiResult(JsonObject Document, IReadOnlyList<string> Rules);

internal static class OpenApiDocument
{
    public const string Version = "3.1.0";

    private const string Json = "application/json";

    public const string Static = "x-agni-static";

    public const string Requires = "requires ";

    public const string KeyScheme = "programKey";
    public const string PersonScheme = "signIn";

    public const string OwnedRows = "only the rows of '";

    private static readonly JsonSerializerOptions Layout = new()
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Text(JsonNode document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document.ToJsonString(Layout) + "\n";
    }

    public static OpenApiResult Build(string title, string version, WebFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var schemas = new OpenApiSchemas();
        var rules = new List<string>();
        var paths = new SortedDictionary<string, JsonObject>(StringComparer.Ordinal);
        var templates = new Dictionary<string, RouteFacts>(StringComparer.Ordinal);
        foreach (RouteFacts route in facts.Routes)
        {
            var own = new List<string>();
            string shape = RouteFactsReader.ShapeOf(route.Route.Pieces);
            RouteFacts first = templates.TryGetValue(shape, out RouteFacts? known) ? known : templates[shape] = route;
            JsonObject operation = Operation(route, first, schemas, own);
            if (own.Count > 0)
            {
                operation["x-agni-rules"] = new JsonArray([.. own.Select(static rule => (JsonNode)JsonValue.Create(rule))]);
            }

            rules.AddRange(own.Select(rule => route.Method + " " + route.Template + ": " + rule));
            if (!paths.TryGetValue(first.Template, out JsonObject? item))
            {
                paths[first.Template] = item = [];
            }

            item[route.Method.ToLowerInvariant()] = operation;
        }

        var pathsNode = new JsonObject();
        foreach ((string template, JsonObject item) in paths)
        {
            var ordered = new JsonObject();
            foreach (string method in new[] { "get", "put", "post", "delete" })
            {
                if (item[method] is { } operation)
                {
                    item.Remove(method);
                    ordered[method] = operation;
                }
            }

            pathsNode[template] = ordered;
        }

        var document = new JsonObject
        {
            ["openapi"] = Version,
            ["info"] = new JsonObject { ["title"] = title, ["version"] = version },
            ["paths"] = pathsNode,
            ["components"] = new JsonObject { ["schemas"] = schemas.Components() },
        };
        var schemes = new JsonObject();
        if (facts.Routes.Any(TakesPerson))
        {
            schemes[PersonScheme] = new JsonObject
            {
                ["type"] = "apiKey",
                ["in"] = "cookie",
                ["name"] = AccessCookies.SessionName,
                ["description"] = "The cookie of a signed-in person, given by POST /account/sign-in and /account/sign-in/code. x-agni-access names who may call.",
            };
        }

        if (facts.Routes.Any(TakesKey))
        {
            schemes[KeyScheme] = new JsonObject
            {
                ["type"] = "http",
                ["scheme"] = "bearer",
                ["description"] = "A key that a person who manages the service made for the calling program, sent in the header Authorization: Bearer. x-agni-access names the right the key needs.",
            };
        }

        if (schemes.Count > 0)
        {
            document["components"]!["securitySchemes"] = schemes;
        }

        if (facts.Statics.Count > 0)
        {
            document[Static] = new JsonArray([.. facts.Statics.Select(static line => (JsonNode)new JsonObject { ["address"] = line.Address, ["access"] = Texts(line.Access) })]);
            rules.AddRange(facts.Statics.Select(static line => StaticFacts.Method + " " + line.Address + ": files served by their exact address, for " + string.Join(" or ", line.Access)));
        }

        return new OpenApiResult(document, rules);
    }

    private static JsonObject Operation(RouteFacts route, RouteFacts first, OpenApiSchemas schemas, List<string> rules)
    {
        var operation = new JsonObject { ["operationId"] = route.Function };
        if (route.Intent.Length > 0)
        {
            operation["summary"] = route.Intent;
        }

        var parameters = new JsonArray();
        foreach (RouteInputFacts input in route.Inputs)
        {
            switch (input.Source)
            {
                case WebInputSource.Path or WebInputSource.Query or WebInputSource.Header:
                    parameters.Add(new JsonObject
                    {
                        ["name"] = input.Source == WebInputSource.Path ? PathName(route, first, input.Name) : input.Key,
                        ["in"] = input.Source switch { WebInputSource.Path => "path", WebInputSource.Query => "query", _ => "header" },
                        ["required"] = input.Required,
                        ["schema"] = schemas.Of(input.Type, input.Name, rules),
                    });
                    break;
                case WebInputSource.Page:
                    parameters.Add(new JsonObject
                    {
                        ["name"] = PageNames.AfterField,
                        ["in"] = "query",
                        ["required"] = false,
                        ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 0, ["maximum"] = 9_007_199_254_740_991, ["default"] = 0 },
                        ["description"] = "the field next of the page before; 0 or left out for the first page",
                    });
                    parameters.Add(new JsonObject
                    {
                        ["name"] = PageNames.RowsField,
                        ["in"] = "query",
                        ["required"] = false,
                        ["schema"] = new JsonObject { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = route.Limits.Rows, ["default"] = Math.Min(50, route.Limits.Rows) },
                    });
                    rules.Add("after: a marker that only an earlier answer of this route gave");
                    break;
                case WebInputSource.Upload:
                    operation["requestBody"] = new JsonObject
                    {
                        ["required"] = true,
                        ["content"] = new JsonObject(route.Pictures.Select(static picture => KeyValuePair.Create(picture, (JsonNode?)new JsonObject()))),
                    };
                    break;
                case WebInputSource.Json or WebInputSource.Form:
                    operation["requestBody"] = new JsonObject
                    {
                        ["required"] = true,
                        ["content"] = new JsonObject
                        {
                            [input.Source == WebInputSource.Json ? Json : "application/x-www-form-urlencoded"] = new JsonObject { ["schema"] = schemas.Of(input.Type, input.Name, rules) },
                        },
                    };
                    break;
            }
        }

        if (parameters.Count > 0)
        {
            operation["parameters"] = parameters;
        }

        operation["responses"] = Responses(route, schemas, rules);
        if (route.IsPublic)
        {
            operation["security"] = new JsonArray();
        }
        else
        {
            var ways = new JsonArray();
            if (TakesPerson(route))
            {
                ways.Add(new JsonObject { [PersonScheme] = new JsonArray() });
            }

            if (TakesKey(route))
            {
                ways.Add(new JsonObject { [KeyScheme] = new JsonArray() });
            }

            operation["security"] = ways;
        }

        operation["x-agni-access"] = Texts(route.Access);
        if (route.Needs.Count > 0)
        {
            operation["x-agni-needs"] = new JsonArray([.. route.Needs.Select(static need => (JsonNode)JsonValue.Create(need))]);
        }

        var limits = new JsonObject { ["body"] = route.Limits.BodyBytes, ["seconds"] = route.Limits.Seconds };
        if (route.HasPage)
        {
            limits["rows"] = route.Limits.Rows;
        }

        limits["per_minute"] = route.Limits.PerMinute;
        operation["x-agni-limits"] = limits;
        if (!route.IsPublic)
        {
            rules.Add("who may call: " + string.Join(" or ", route.Access) + (route.Needs.Count > 0 ? ", needs " + string.Join(", ", route.Needs) : string.Empty));
        }

        rules.Add(string.Create(CultureInfo.InvariantCulture, $"at most {route.Limits.PerMinute} requests a minute, an answer within {route.Limits.Seconds} seconds"));
        if (route.Body is not null || route.HasUpload)
        {
            rules.Add(string.Create(CultureInfo.InvariantCulture, $"a body of at most {route.Limits.BodyBytes} bytes"));
        }

        rules.AddRange(route.Requires.Select(static promise => promise));
        rules.AddRange(route.Tables.Where(static table => table.Line.StartsWith("owned", StringComparison.Ordinal))
            .Select(static table => OwnedRows + table.Table + "' that belong to the person asking"));
        return operation;
    }

    private static bool TakesPerson(RouteFacts route) => route.Route.Access.Any(static term => term.Kind is not (WebAccessKind.Key or WebAccessKind.Public));

    private static bool TakesKey(RouteFacts route) => route.Route.Access.Any(static term => term.Kind == WebAccessKind.Key);

    private static JsonArray Texts(IEnumerable<string> items) => new([.. items.Select(static item => (JsonNode)JsonValue.Create(item))]);

    private static string PathName(RouteFacts route, RouteFacts first, string name)
    {
        for (int at = 0; at < route.Route.Pieces.Count; at++)
        {
            if (route.Route.Pieces[at] is { IsValue: true } piece && piece.Text == name)
            {
                return first.Route.Pieces[at].Text;
            }
        }

        return name;
    }

    private static JsonObject Header(string name) =>
        new() { [name] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "string" }, ["required"] = true } };

    private static JsonObject Responses(RouteFacts route, OpenApiSchemas schemas, List<string> rules)
    {
        var responses = new SortedDictionary<int, JsonObject>();
        var ok = new JsonObject { ["description"] = route.Intent.Length > 0 ? route.Intent : "The answer" };
        if (route.SendsFile)
        {
            ok["content"] = new JsonObject { ["application/octet-stream"] = new JsonObject() };
            ok["headers"] = Header("Content-Disposition");
        }
        else if (route.OkStatus != 303 && route.OkType is { } type)
        {
            ok["content"] = new JsonObject { [route.OkContent] = new JsonObject { ["schema"] = schemas.Of(type, "answer", rules) } };
        }

        if (route.OkStatus is 201 or 303)
        {
            ok["headers"] = Header("Location");
        }

        responses[route.OkStatus] = ok;
        var failures = new SortedDictionary<int, (List<string> Texts, List<string> Kinds)>();
        void Add(int status, string text, string kind)
        {
            if (!failures.TryGetValue(status, out (List<string> Texts, List<string> Kinds) found))
            {
                failures[status] = found = ([], []);
            }

            if (!found.Texts.Contains(text, StringComparer.Ordinal))
            {
                found.Texts.Add(text);
            }

            found.Kinds.Add(kind);
        }

        foreach (RouteFailureFacts failure in route.Failures)
        {
            Add(failure.Status, failure.Text, OpenApiSchemas.KindOf(failure.Case));
        }

        foreach ((int status, string text, string[] kinds) in route.FrameworkFailures)
        {
            foreach (string kind in kinds)
            {
                Add(status, text, kind);
            }
        }

        foreach ((int status, (List<string> texts, List<string> kinds)) in failures)
        {
            responses[status] = new JsonObject
            {
                ["description"] = string.Join("; ", texts),
                ["content"] = new JsonObject { ["application/problem+json"] = new JsonObject { ["schema"] = schemas.Problem() } },
                ["x-agni-kinds"] = new JsonArray([.. kinds.Distinct(StringComparer.Ordinal).Select(static kind => (JsonNode)JsonValue.Create("about:blank#" + kind))]),
            };
        }

        var node = new JsonObject();
        foreach ((int status, JsonObject response) in responses)
        {
            node[status.ToString(CultureInfo.InvariantCulture)] = response;
        }

        return node;
    }
}
