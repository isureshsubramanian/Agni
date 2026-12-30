using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AgniWeb.Front;

internal sealed record PermissionRules(long MostRows, ActionRoute[] Routes, SiteAddress[] PublicAddresses)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public OperationPlan? Operations { get; init; }

    internal static PermissionRules From(Site site, Declarations declarations)
    {
        ActionRoute[] routes = [.. declarations.Routes.OrderBy(static r => r.Address.Name, StringComparer.Ordinal)
            .Select(static r => new ActionRoute(Sorted(r.Address), [.. r.Actions.OrderBy(static a => a.Name, StringComparer.Ordinal).Select(Sorted)]))];
        SiteAddress[] open = [.. site.Addresses.Concat(routes.Select(static r => r.Address))
            .Where(static a => a.Access == SiteAddress.Everybody).OrderBy(static a => a.Name, StringComparer.Ordinal).Select(Sorted)];
        return new(declarations.MostRows, routes, open) { Operations = declarations.Operations?.Ordered() };
    }

    private static Field[] Sorted(IEnumerable<Field> fields) => [.. fields.OrderBy(static f => f.Name, StringComparer.Ordinal)];

    private static SiteAddress Sorted(SiteAddress address) => address with { Takes = Sorted(address.Takes), Gives = Sorted(address.Gives) };

    private static RowAction Sorted(RowAction action) => action with
    {
        RequireAll = [.. action.RequireAll.OrderBy(static c => JsonSerializer.Serialize(c, DeclarationJson.Default.Condition), StringComparer.Ordinal)],
        Allow = action.Allow is Identified people
            ? new Identified([.. people.AnyOf.OrderBy(static r => JsonSerializer.Serialize(r, DeclarationJson.Default.Reason), StringComparer.Ordinal)])
            : action.Allow,
        Effect = action.Effect switch
        {
            ReadOne one => one with { Gives = Sorted(one.Gives) },
            ReadMany many => many with { Gives = Sorted(many.Gives) },
            ChangeOne change => change with { Gives = Sorted(change.Gives), Writes = Sorted(change.Writes) },
            Create add => add with { Gives = Sorted(add.Gives), Writes = Sorted(add.Writes) },
            _ => action.Effect,
        },
    };
}

internal sealed record HumanReview(string Reviewer, DateTimeOffset At, string For)
{
    internal bool Matches(string expected, DateTimeOffset now) =>
        SiteCheck.IsFieldName(Reviewer) && At != default && At <= now && For == expected;
}

internal sealed record PermissionReview(int Version, PermissionRules Rules, string RulesId, string PublicId,
    HumanReview? ActionReview, HumanReview? PublicReview)
{
    internal const string FileName = "agni.web.permissions.json";
    private const string Invalid = "The permission file is unreadable or invalid. Restore a reviewed copy.";

    internal static PermissionReview Proposed(PermissionRules rules) =>
        new(1, rules, Id("actions", rules, DeclarationJson.Default.PermissionRules),
            Id("public", rules.PublicAddresses, DeclarationJson.Default.SiteAddressArray), null, null);

    private static string Id<T>(string purpose, T value, JsonTypeInfo<T> type) =>
        "v1-" + purpose + "-" + Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, type)));

    internal string? Problem(PermissionReview? saved, DateTimeOffset now)
    {
        if (saved is null || saved.Version != Version)
        {
            return "The current site needs a human-reviewed permission file.";
        }

        if (saved.RulesId != RulesId || saved.PublicId != PublicId ||
            !JsonElement.DeepEquals(JsonSerializer.SerializeToElement(saved.Rules, DeclarationJson.Default.PermissionRules),
                JsonSerializer.SerializeToElement(Rules, DeclarationJson.Default.PermissionRules)))
        {
            return "The permissions changed. Review the current rules again.";
        }

        if (saved.ActionReview?.Matches(RulesId, now) != true)
        {
            return "The actions need a human review of the current rules.";
        }

        return Rules.PublicAddresses.Length != 0 && saved.PublicReview?.Matches(PublicId, now) != true
            ? "The public addresses need their own human review." : null;
    }

    internal static async Task<(PermissionReview? Saved, string? Error)> ReadAsync(string folder, CancellationToken cancellationToken)
    {
        string path = Path.Combine(folder, FileName);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return (null, Invalid);
            }

            await using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            long size = stream.Length;
            if (size is < 1 or > Frame.Most)
            {
                return (null, Invalid);
            }

            byte[] bytes = new byte[(int)size];
            await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            if (stream.Length != bytes.Length)
            {
                return (null, Invalid);
            }

            PermissionReview? saved = JsonSerializer.Deserialize(bytes, DeclarationJson.Default.PermissionReview);
            return saved is null ? (null, Invalid) : (saved, null);
        }
        catch (FileNotFoundException)
        {
            return (null, null);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or IOException or JsonException or NotSupportedException)
        {
            return (null, Invalid);
        }
    }
}
