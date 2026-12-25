using System.Text.Json;
using System.Text.Json.Nodes;
using Agni.SpecQuality;

namespace Agni.Lock;

public static class OpenApprovals
{
    public const string Field = "openToEverybody";

    private const string KindField = "kind";

    private const string ProgramField = "program";

    private const string FunctionField = "function";

    private const string ApprovedByField = "approvedBy";

    public static IReadOnlyList<OpenApproval> InOrder(IEnumerable<OpenApproval> approvals) =>
        [.. approvals
            .OrderBy(static approval => approval.Kind.Name, StringComparer.Ordinal)
            .ThenBy(static approval => approval.Subject, StringComparer.Ordinal)
            .ThenBy(static approval => approval.Program, StringComparer.Ordinal)
            .ThenBy(static approval => approval.Function, StringComparer.Ordinal)];

    public static void Put(JsonNode root, IReadOnlyList<OpenApproval> approvals)
    {
        ArgumentNullException.ThrowIfNull(root);
        ArgumentNullException.ThrowIfNull(approvals);
        JsonObject written = root.AsObject();
        written.Remove(Field);
        if (approvals.Count == 0)
        {
            return;
        }

        var list = new JsonArray();
        foreach (OpenApproval approval in InOrder(approvals))
        {
            var entry = new JsonObject
            {
                [KindField] = approval.Kind.Name,
                [ProgramField] = approval.Program,
                [approval.Kind.SubjectField] = approval.Subject,
            };
            if (approval.Kind.NeedsFunction)
            {
                entry[FunctionField] = approval.Function;
            }

            entry[ApprovedByField] = approval.ApprovedBy;
            list.Add(entry);
        }

        written[Field] = list;
    }

    public static string Added(OpenApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return approval.Kind == OpenKind.SharedTable
            ? $"added {approval.Kind.Name} {approval.Subject}, whose every row every caller of the routes reaches, approved by {approval.ApprovedBy}"
            : approval.Kind == OpenKind.PublicFiles
            ? $"added {approval.Kind.Name} {approval.Subject} that everybody can read, from the folder {approval.Function}, approved by {approval.ApprovedBy}"
            : $"added {approval.Kind.Name} {approval.Subject} that everybody can call, answered by {approval.Function}, approved by {approval.ApprovedBy}";
    }

    public static string Removed(OpenApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        string program = approval.Program.Length == 0 ? string.Empty : $" of the program {approval.Program}";
        return approval.Kind == OpenKind.SharedTable
            ? $"removed {approval.Kind.Name} {approval.Subject}{program}: no shared line of this file names it any more, so its approval is removed"
            : $"removed {approval.Kind.Name} {approval.Subject}{program} {(approval.Kind == OpenKind.PublicFiles ? "from the folder" : "answered by")} {approval.Function}: "
                + "nothing public of this file matches it any more, so its approval is removed";
    }

    public static string Shown(OpenApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        return approval.Kind == OpenKind.SharedTable ? $"shared \"{approval.Subject}\""
            : $"{approval.Subject}, {(approval.Kind == OpenKind.PublicFiles ? "from the folder" : "answered by")} {approval.Function}";
    }

    internal static IReadOnlyList<OpenApproval> Read(JsonElement root, List<string> problems)
    {
        if (!root.TryGetProperty(Field, out JsonElement list))
        {
            return [];
        }

        if (list.ValueKind != JsonValueKind.Array)
        {
            problems.Add($"its \"{Field}\" is not a list");
            return [];
        }

        var approvals = new List<OpenApproval>();
        foreach (JsonElement item in list.EnumerateArray())
        {
            if (ReadEntry(item, problems) is not { } approval)
            {
                continue;
            }

            if (approvals.Any(other => other.Kind == approval.Kind
                && string.Equals(other.Program, approval.Program, StringComparison.Ordinal)
                && string.Equals(other.Subject, approval.Subject, StringComparison.Ordinal)))
            {
                problems.Add($"the {approval.Kind.Name} {approval.Subject} is listed twice in \"{Field}\"");
                continue;
            }

            approvals.Add(approval);
        }

        return approvals;
    }

    private static OpenApproval? ReadEntry(JsonElement item, List<string> problems)
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            problems.Add($"an entry in \"{Field}\" is not an object");
            return null;
        }

        string? kindName = TextOf(item, KindField);
        if (OpenKind.Find(kindName) is not { } kind)
        {
            problems.Add(kindName is null
                ? $"an entry in \"{Field}\" has no \"{KindField}\""
                : $"an entry in \"{Field}\" has the unknown kind '{DatabaseSheet.Shown(kindName)}', which may come from a newer version of Agni");
            return null;
        }

        string[] known = kind.NeedsFunction ? [KindField, ProgramField, kind.SubjectField, FunctionField, ApprovedByField] : [KindField, ProgramField, kind.SubjectField, ApprovedByField];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        bool sound = true;
        foreach (JsonProperty property in item.EnumerateObject())
        {
            if (!known.Contains(property.Name, StringComparer.Ordinal))
            {
                problems.Add($"a {kind.Name} entry in \"{Field}\" has the unknown field '{property.Name}'");
                sound = false;
            }
            else if (!seen.Add(property.Name))
            {
                problems.Add($"a {kind.Name} entry in \"{Field}\" has the field '{property.Name}' twice");
                sound = false;
            }
        }

        string? program = TextOf(item, ProgramField);
        string? subject = TextOf(item, kind.SubjectField);
        string? function = kind.NeedsFunction ? TextOf(item, FunctionField) : string.Empty;
        string? approvedBy = TextOf(item, ApprovedByField);
        if (program is null || subject is null || function is null || approvedBy is null)
        {
            problems.Add(kind.NeedsFunction
                ? $"a {kind.Name} entry in \"{Field}\" needs \"{ProgramField}\", \"{kind.SubjectField}\", \"{FunctionField}\" and \"{ApprovedByField}\" as texts"
                : $"a {kind.Name} entry in \"{Field}\" needs \"{ProgramField}\", \"{kind.SubjectField}\" and \"{ApprovedByField}\" as texts");
            return null;
        }

        if (!kind.IsValidSubject(subject))
        {
            problems.Add(kind == OpenKind.PublicFiles
                ? $"the {kind.Name} entry '{DatabaseSheet.Shown(subject)}' in \"{Field}\" is not an address such as /app"
                : kind.NeedsFunction
                ? $"the {kind.Name} entry '{subject}' in \"{Field}\" is not a method and an address shape such as GET /items/{{}}"
                : $"the {kind.Name} entry '{DatabaseSheet.Shown(subject)}' in \"{Field}\" is not a table name of lower-case letters, digits and _");
            return null;
        }

        if (kind.NeedsFunction && !IsFunctionName(function))
        {
            problems.Add($"the {kind.Name} {subject} in \"{Field}\" names '{function}', which is not a full function name such as main.get_item");
            return null;
        }

        if (!NamedApprovals.Valid(approvedBy) || !IsShown(program))
        {
            problems.Add($"the {kind.Name} {subject} in \"{Field}\" has no usable \"{ApprovedByField}\" or \"{ProgramField}\"");
            return null;
        }

        return sound ? new OpenApproval(kind, program, subject, function, approvedBy) : null;
    }

    public static bool IsFunctionName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        int dot = name.LastIndexOf('.');
        return dot > 0 && dot < name.Length - 1 && IsShown(name);
    }

    private static bool IsShown(string text) => string.Equals(DatabaseSheet.Shown(text), text, StringComparison.Ordinal);

    private static string? TextOf(JsonElement item, string name) =>
        item.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
