using System.Text.Json.Nodes;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;

namespace Agni.Cli;

internal sealed record EdgeProgram(
    IReadOnlyList<CheckedFile> Files,
    CheckedFile Entry,
    WebFacts Facts,
    IReadOnlySet<string> UnapprovedTables,
    IReadOnlyDictionary<string, EdgeSaved> SavedAccess)
{
    public AgniType? Settings { get; } = Files.Select(static file => file.Serve).FirstOrDefault(static serve => serve is not null)?.Settings;

    public CheckedAccountsLine? Accounts { get; } = Files.SelectMany(static file => file.AccountsLines).FirstOrDefault();

    public IReadOnlyList<string> EveryRole => Accounts is { } line ? [.. line.Manager.Owner.Cases.Select(static role => role.Name)] : [];

    public IReadOnlyList<CheckedTableLine> TableLines { get; } = [.. Files.SelectMany(static file => file.TableLines)];

    public DatabaseSettings? Database { get; } = Files.Select(static file => file.DatabaseSettings).FirstOrDefault(static found => found is not null);

    public OwnerDatabaseStructure? Structure => Database?.Description is { } saved && saved.Engine == Database.Engine ? saved.Structure : null;

    public IReadOnlyList<EdgeSite> Sites()
    {
        var values = new EdgeValues(Files);
        var found = new SortedDictionary<string, JsonNode?>(StringComparer.Ordinal);
        foreach (CheckedFile file in Files)
        {
            foreach (WebCallUse use in file.WebCalls.Calls.Values.OrderBy(static use => use.Address.Span.Start))
            {
                if (!file.WebCalls.Addresses.TryGetValue(use.Address, out WebAddressShape? shape))
                {
                    continue;
                }

                try
                {
                    JsonNode? made = use.Answer.Kind == TypeKind.Nothing ? null : values.Valid(use.Answer);
                    if (found.GetValueOrDefault(shape.Site) is JsonObject before && made is JsonObject more)
                    {
                        foreach ((string name, JsonNode? value) in more)
                        {
                            before.TryAdd(name, value?.DeepClone());
                        }
                    }
                    else if (made is not null || !found.ContainsKey(shape.Site))
                    {
                        found[shape.Site] = made;
                    }
                }
                catch (EdgeUnknownException)
                {
                    continue;
                }
            }
        }

        return [.. found.Select(static pair => new EdgeSite(pair.Key, pair.Value?.ToJsonString() ?? "null"))];
    }
}
