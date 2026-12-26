using System.Text.Json;

namespace Agni.Web;

internal sealed record EdgePlan(
    IReadOnlyList<EdgeSite> Sites,
    IReadOnlyList<string> SecretFields,
    IReadOnlyList<EdgeCase> Cases)
{
    public const string Variable = "AGNI_EDGE_PLAN";

    public const string AnswersSuffix = ".answers";

    public const string Mark = "agni-mark";

    public const long FirstMarkNumber = 1_730_000_000;

    public const int ShortestSecret = 8;

    public static string Write<T>(T value) => JsonSerializer.Serialize(value);

    public static T Read<T>(string text) => JsonSerializer.Deserialize<T>(text) ?? throw new InvalidDataException("The plan of the made requests is empty.");
}

internal sealed record EdgeSite(string Site, string Text);

internal sealed record EdgeAsker(bool SignedIn, IReadOnlyList<string> Roles, bool Fresh)
{
    public static EdgeAsker Stranger { get; } = new(false, [], false);
}

internal sealed record EdgeRequest(string Method, string Address, IReadOnlyDictionary<string, string> Headers, string? ContentType, string Body)
{
    public long? DeclaredLength { get; init; }
}

internal sealed record EdgeWanted(int Status, string Kind, string Place)
{
    public static EdgeWanted Sound { get; } = new(0, string.Empty, string.Empty);

    public string NotRefusedAt { get; init; } = string.Empty;
}

internal sealed record EdgeCase(int Number, EdgeAsker Asker, EdgeRequest Request, EdgeWanted Wanted, bool UsesDatabase)
{
    public IReadOnlyList<string> OwnFailures { get; init; } = [];

    public string StopsInTests { get; init; } = string.Empty;

    public EdgeRows? Rows { get; init; }
}

internal sealed record EdgeRows(
    string Engine,
    IReadOnlyList<EdgeTable> Tables,
    IReadOnlyList<IReadOnlyList<EdgeHole>> Holes,
    IReadOnlyList<EdgeRequest> Makers,
    EdgeAsker Owner,
    bool Changes)
{
    public bool Approved { get; init; }
}

internal sealed record EdgeTable(string Name, IReadOnlyList<EdgeColumn> Columns)
{
    public EdgeColumn? Key => Columns.FirstOrDefault(static column => column.IsOwner) ?? Columns.FirstOrDefault(static column => column.IsLink);
}

internal sealed record EdgeColumn(string Name, string Kind, bool MayBeEmpty)
{
    public bool IsOwner { get; init; }

    public bool IsLink { get; init; }

    public string ParentTable { get; init; } = string.Empty;

    public string ParentColumn { get; init; } = string.Empty;

    public string? Marked { get; init; }

    public string? Plain { get; init; }

    public string? Other { get; init; }

    public bool IsRead => Kind is "Int" or "Text" or "Float" or "Bool";
}

internal sealed record EdgeHole(string Token, string Table, string Column);

internal sealed record EdgeReply(int Status, string Text, bool WasCut, string? MissingSite, IReadOnlyList<string> Headers);

internal sealed record EdgeResult(int Number, string Outcome, int Status, string Got, string Reason)
{
    public const string Passed = "passed";

    public const string Failed = "failed";

    public const string Skipped = "skipped";

    public const string Open = "open";

    public string Row { get; init; } = string.Empty;

    public string Address { get; init; } = string.Empty;
}
