using System.Text.Json;
using Agni.Runtime;
using Agni.Semantics;
using Agni.Web;

namespace Agni.Cli;

internal sealed record EdgeSaved(IReadOnlyList<string> Access, bool NeedsFresh);

internal sealed class EdgeAccess(IReadOnlyList<RouteAccessTerm> terms, EdgeSaved? saved, IReadOnlyList<string> everyRole, bool fresh)
{
    public const string Public = "public";

    public const string SignedIn = "signed_in";

    private readonly string[] _written = [.. terms.Select(static term => term.Kind switch
    {
        WebAccessKind.Public => Public,
        WebAccessKind.SignedIn => SignedIn,
        WebAccessKind.Key => "key " + term.Case?.Name,
        _ => term.Case?.Name ?? string.Empty,
    })];

    public IReadOnlyList<string> Written => _written;

    public IReadOnlyList<string>? Saved => saved?.Access;

    public bool LetsStrangersIn => _written.Contains(Public, StringComparer.Ordinal);

    public bool LetsEveryoneSignedIn => LetsStrangersIn || _written.Contains(SignedIn, StringComparer.Ordinal);

    public IReadOnlyList<string> Roles => [.. _written.Where(everyRole.Contains)];

    public EdgeAsker? Right(IReadOnlyList<string>? without = null) =>
        LetsStrangersIn ? EdgeAsker.Stranger
            : LetsEveryoneSignedIn ? new EdgeAsker(true, [], fresh)
            : Roles.FirstOrDefault(role => without?.Contains(role, StringComparer.Ordinal) != true) is { } found ? new EdgeAsker(true, [found], fresh)
            : null;

    public IEnumerable<(string Name, EdgeAsker Asker, EdgeWanted Wanted, string Note)> Refused(bool hasAccounts)
    {
        if (Refuses(EdgeAsker.Stranger, out string note))
        {
            yield return ("nobody is signed in", EdgeAsker.Stranger, new EdgeWanted(401, "no-login", string.Empty), note);
        }

        if (!hasAccounts)
        {
            yield break;
        }

        var plain = new EdgeAsker(true, [], true);
        if (Refuses(plain, out note))
        {
            yield return ("a signed-in person without a role asks", plain, new EdgeWanted(403, "not-allowed", string.Empty), note);
        }

        foreach (string role in everyRole)
        {
            var other = new EdgeAsker(true, [role], true);
            if (Refuses(other, out note))
            {
                yield return ($"a person with only the role {role} asks", other, new EdgeWanted(403, "not-allowed", string.Empty), note);
            }
        }

        if ((fresh || saved is { NeedsFresh: true }) && Right() is { SignedIn: true } right)
        {
            yield return ("the person did not prove again who they are", right with { Fresh = false }, new EdgeWanted(403, "needs-fresh-proof", string.Empty),
                fresh ? string.Empty : "the route line has no needs fresh, but the saved description says needs fresh");
        }
    }

    public static async Task<IReadOnlyDictionary<string, EdgeSaved>> SavedAsync(string path, CancellationToken cancellationToken)
    {
        var found = new Dictionary<string, EdgeSaved>(StringComparer.Ordinal);
        if (!File.Exists(path))
        {
            return found;
        }

        try
        {
            using var document = JsonDocument.Parse(await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false));
            if (document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(OpenApiDocument.Static, out JsonElement lines) && lines.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement line in lines.EnumerateArray())
                {
                    if (Words(line, "access") is { } access && line.TryGetProperty("address", out JsonElement address) && address.ValueKind == JsonValueKind.String)
                    {
                        found[KeyOf(StaticFacts.Method, address.GetString()!)] = new EdgeSaved(access, NeedsFresh: false);
                    }
                }
            }

            if (document.RootElement.ValueKind != JsonValueKind.Object || !document.RootElement.TryGetProperty("paths", out JsonElement paths) || paths.ValueKind != JsonValueKind.Object)
            {
                return found;
            }

            foreach (JsonProperty address in paths.EnumerateObject().Where(static address => address.Value.ValueKind == JsonValueKind.Object))
            {
                foreach (JsonProperty method in address.Value.EnumerateObject())
                {
                    if (Words(method.Value, "x-agni-access") is { } access)
                    {
                        found[KeyOf(method.Name.ToUpperInvariant(), address.Name)] = new EdgeSaved(access, Words(method.Value, "x-agni-needs")?.Contains("fresh", StringComparer.Ordinal) == true);
                    }
                }
            }
        }
        catch (JsonException)
        {
            found.Clear();
        }

        return found;
    }

    public static string KeyOf(string method, string address) =>
        method + " " + string.Join('/', address.Split('/').Select(static piece => piece.StartsWith('{') ? "{}" : piece));

    private static string[]? Words(JsonElement holder, string name) =>
        holder.ValueKind == JsonValueKind.Object && holder.TryGetProperty(name, out JsonElement words) && words.ValueKind == JsonValueKind.Array
            ? [.. words.EnumerateArray().Where(static word => word.ValueKind == JsonValueKind.String).Select(static word => word.GetString()!)]
            : null;

    private bool Refuses(EdgeAsker asker, out string note)
    {
        note = string.Empty;
        if (!Allows(_written, asker))
        {
            return true;
        }

        if (saved is null || Allows(saved.Access, asker))
        {
            return false;
        }

        note = $"the route line says access {string.Join(", ", _written)}, but the saved description says {string.Join(", ", saved.Access)}";
        return true;
    }

    private static bool Allows(IReadOnlyList<string> access, EdgeAsker asker) =>
        access.Contains(Public, StringComparer.Ordinal)
        || asker.SignedIn && (access.Contains(SignedIn, StringComparer.Ordinal) || asker.Roles.Any(role => access.Contains(role, StringComparer.Ordinal)));
}
