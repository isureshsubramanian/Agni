using System.Text.Json.Nodes;
using Agni.Core;
using Agni.Semantics;

namespace Agni.Cli;

internal static class EdgeSettings
{
    private static readonly string[] s_secretWords = ["key", "keys", "apikey", "secret", "secrets", "password", "passwords", "token", "tokens"];

    private static readonly string[] s_openWords = ["public", "publishable"];

    public static IReadOnlyList<string> Expressions(IReadOnlyList<CheckedFile> files, CheckedFile entry, AgniType? settings, CoreProgram core)
    {
        if (settings is null)
        {
            return [string.Empty];
        }

        var source = new EdgeSource(files, entry);
        FunctionReach reach = FunctionReach.Of(core);
        var found = new List<string>();
        foreach (CheckedFile file in files.OrderBy(file => ReferenceEquals(file, entry) ? 0 : 1))
        {
            found.AddRange(file.Functions
                .Where(function => function.Parameters.Count == 0 && !function.IsAsync && !function.IsBuiltIn && ReferenceEquals(function.ReturnType, settings) && function.Declaration is not null
                    && !file.SettingsCalls.Keys.Any(call => call.Span.Start >= function.Declaration.Span.Start && call.Span.End <= function.Declaration.Span.End)
                    && core.Functions.Any(made => (made.Name == function.Name || made.Name == file.ModuleName + "." + function.Name) && reach.LabelsOf(made.Name) == FunctionLabels.None))
                .Select(function => source.Named(function) + "()"));
        }

        try
        {
            if (settings.Data is { Cases: [var shape] })
            {
                var made = new JsonObject();
                foreach (FieldSymbol field in shape.Fields)
                {
                    var values = new EdgeValues(files) { TextMark = "agni-edge-" + field.Name };
                    made[field.JsonName] = field.Type.Kind == TypeKind.Secret ? JsonValue.Create("agni-edge-secret-" + field.Name)
                        : field.Type.Kind == TypeKind.Option ? null
                        : values.Valid(field.Type);
                }

                found.Add(source.Of(settings, made));
            }
        }
        catch (EdgeUnknownException)
        {
            return found;
        }

        return found;
    }

    public static IReadOnlyList<string> SecretFields(AgniType? settings) =>
        settings?.Data is { Cases: [var shape] }
            ? [.. shape.Fields.Where(static field => Unwrapped(field.Type).Kind == TypeKind.Secret
                || Unwrapped(field.Type).Kind == TypeKind.Text && NamesSecret(field.Name)).Select(static field => field.Name)]
            : [];

    private static bool NamesSecret(string field)
    {
        string[] words = field.ToLowerInvariant().Split('_');
        return words.Any(s_secretWords.Contains) && !words.Any(s_openWords.Contains);
    }

    private static AgniType Unwrapped(AgniType type) => type.Kind == TypeKind.Option ? type.Element! : type;
}
