using System.Globalization;
using System.Text.Json;
using Agni.Diagnostics;
using Agni.Runtime;
using Agni.Semantics;

namespace Agni.Cli;

internal static class WebRoutesCommand
{
    private const string None = "none";

    public static string Line(RouteFacts route)
    {
        ArgumentNullException.ThrowIfNull(route);
        string[] parts =
        [
            route.Method + " " + route.Address,
            "access " + string.Join(" or ", route.Access),
            "needs " + (route.Needs.Count == 0 ? None : string.Join(", ", route.Needs)),
            "with " + LimitsText(route.Limits, route.HasPage),
            "inputs " + (route.Inputs.Count == 0 ? None : string.Join(", ", route.Inputs.Select(static input => input.Text))),
            "answers " + AnswerText(route),
            "fails " + string.Join(", ", FailureTexts(route)),
            "tables " + (route.Tables.Count == 0 ? None : string.Join(", ", route.Tables.Select(static table => table.Table + " (" + table.Line + ")"))),
            "labels " + (route.Labels.Count == 0 ? None : string.Join(", ", route.Labels)),
            "approval " + (!route.IsPublic ? "not needed" : route.WaitsForApproval ? "waiting" : "given"),
        ];
        return string.Join(" | ", parts);
    }

    public static string Line(StaticFacts line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return string.Join(" | ",
            StaticFacts.Method + " " + line.Address,
            "access " + string.Join(" or ", line.Access),
            "folder " + line.Written.Folder,
            "files " + line.Files.Count.ToString(CultureInfo.InvariantCulture),
            "approval " + (!line.Written.IsPublic ? "not needed" : line.WaitsForApproval ? "waiting" : "given"));
    }

    public static async Task<int> WriteAsync(string path, WebFacts facts, bool json, TextWriter output, CancellationToken stop)
    {
        ArgumentNullException.ThrowIfNull(facts);
        if (json)
        {
            await SingleFileCommands.WriteJsonAsync(output, "web routes", path, "listed", ExitCodes.Success, [], [], writer =>
            {
                writer.WriteStartArray("routes");
                foreach (RouteFacts route in facts.Routes)
                {
                    WriteRoute(writer, route);
                }

                writer.WriteEndArray();
                writer.WriteStartArray("staticLines");
                foreach (StaticFacts line in facts.Statics)
                {
                    WriteStatic(writer, line);
                }

                writer.WriteEndArray();
            }, stop).ConfigureAwait(false);
            return ExitCodes.Success;
        }

        IEnumerable<(string Address, string Method, string Line)> lines =
            facts.Routes.Select(static route => (route.Template, route.Method, Line(route))).Concat(facts.Statics.Select(static line => (line.Address, StaticFacts.Method, Line(line))));
        foreach ((_, _, string line) in lines.OrderBy(static line => line.Address, StringComparer.Ordinal).ThenBy(static line => line.Method, StringComparer.Ordinal))
        {
            await output.WriteLineAsync(line.AsMemory(), stop).ConfigureAwait(false);
        }

        if (facts.Routes.Count + facts.Statics.Count == 0)
        {
            await output.WriteLineAsync("The program has no routes.".AsMemory(), stop).ConfigureAwait(false);
        }

        return ExitCodes.Success;
    }

    private static string LimitsText(WebLimits limits, bool paged) =>
        string.Create(CultureInfo.InvariantCulture,
            $"body: {limits.BodyBytes}, seconds: {limits.Seconds}, rows: {(paged ? limits.Rows.ToString(CultureInfo.InvariantCulture) : "no page")}, per_minute: {limits.PerMinute}");

    private static string AnswerText(RouteFacts route) =>
        route.OkStatus.ToString(CultureInfo.InvariantCulture) + (route.OkType is { } type ? " " + type.Name : string.Empty);

    private static IEnumerable<string> FailureTexts(RouteFacts route) =>
        route.Failures.Select(static failure => string.Create(CultureInfo.InvariantCulture, $"{failure.Status} {failure.Case}"))
            .Concat(route.FrameworkFailures.Select(static failure => failure.Status.ToString(CultureInfo.InvariantCulture)));

    private static void WriteStatic(Utf8JsonWriter writer, StaticFacts line)
    {
        writer.WriteStartObject();
        writer.WriteString("address", line.Address);
        writer.WriteString("file", ShownPaths.Source(line.File.Tree.File.Path));
        writer.WriteNumber("line", line.Line);
        Strings(writer, "access", line.Access);
        writer.WriteString("folder", line.Written.Folder);
        writer.WriteNumber("files", line.Files.Count);
        writer.WriteBoolean("public", line.Written.IsPublic);
        writer.WriteBoolean("waitsForApproval", line.Written.IsPublic && line.WaitsForApproval);
        writer.WriteEndObject();
    }

    private static void WriteRoute(Utf8JsonWriter writer, RouteFacts route)
    {
        writer.WriteStartObject();
        writer.WriteString("method", route.Method);
        writer.WriteString("address", route.Address);
        writer.WriteString("function", route.Function);
        writer.WriteString("file", ShownPaths.Source(route.File.Tree.File.Path));
        writer.WriteNumber("line", route.Line);
        Strings(writer, "access", route.Access);
        Strings(writer, "needs", route.Needs);
        writer.WriteStartObject("limits");
        writer.WriteNumber("body", route.Limits.BodyBytes);
        writer.WriteNumber("seconds", route.Limits.Seconds);
        if (route.HasPage)
        {
            writer.WriteNumber("rows", route.Limits.Rows);
        }
        else
        {
            writer.WriteNull("rows");
        }

        writer.WriteNumber("perMinute", route.Limits.PerMinute);
        writer.WriteEndObject();
        writer.WriteStartArray("inputs");
        foreach (RouteInputFacts input in route.Inputs)
        {
            writer.WriteStartObject();
            writer.WriteString("name", input.Name);
            writer.WriteString("from", input.Place);
            writer.WriteString("type", input.Type.Name);
            writer.WriteBoolean("required", input.Required);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartObject("answer");
        writer.WriteNumber("status", route.OkStatus);
        if (route.OkType is { } type)
        {
            writer.WriteString("type", type.Name);
        }
        else
        {
            writer.WriteNull("type");
        }

        writer.WriteEndObject();
        writer.WriteStartArray("failures");
        foreach (RouteFailureFacts failure in route.Failures)
        {
            writer.WriteStartObject();
            writer.WriteNumber("status", failure.Status);
            writer.WriteString("case", failure.Case);
            writer.WriteString("text", failure.Text);
            writer.WriteEndObject();
        }

        foreach ((int status, string text, _) in route.FrameworkFailures)
        {
            writer.WriteStartObject();
            writer.WriteNumber("status", status);
            writer.WriteNull("case");
            writer.WriteString("text", text);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteStartArray("tables");
        foreach (RouteTable table in route.Tables)
        {
            writer.WriteStartObject();
            writer.WriteString("table", table.Table);
            writer.WriteString("line", table.Line);
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        Strings(writer, "labels", route.Labels);
        writer.WriteBoolean("public", route.IsPublic);
        writer.WriteBoolean("waitsForApproval", route.IsPublic && route.WaitsForApproval);
        writer.WriteEndObject();
    }

    private static void Strings(Utf8JsonWriter writer, string name, IReadOnlyList<string> items)
    {
        writer.WriteStartArray(name);
        foreach (string item in items)
        {
            writer.WriteStringValue(item);
        }

        writer.WriteEndArray();
    }
}
