using System.Collections.Frozen;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using AgniWeb.Front;

namespace AgniWeb.Data.Checks;

internal readonly record struct ProgramIdentity(Guid Value);

internal sealed class ProgramPermissions
{
    private readonly byte[] publicKeyInfo;
    private readonly FrozenDictionary<ProgramAction, string> commands;

    private ProgramPermissions(ProgramIdentity program, byte[] publicKeyInfo, DateTimeOffset expires,
        string rulesId, Dictionary<ProgramAction, string> reviewed)
    {
        Program = program;
        this.publicKeyInfo = publicKeyInfo;
        PublicKeyId = Convert.ToHexStringLower(SHA256.HashData(publicKeyInfo));
        Expires = expires;
        RulesId = rulesId;
        commands = reviewed.ToFrozenDictionary();
        ReviewId = ComputeReviewId();
    }

    internal ProgramIdentity Program { get; }
    internal ReadOnlySpan<byte> PublicKeyInfo => publicKeyInfo;
    internal string PublicKeyId { get; }
    internal DateTimeOffset Expires { get; }
    internal string RulesId { get; }
    internal string ReviewId { get; }
    internal int ActionCount => commands.Count;

    internal static ProgramPermissions? Propose(ApprovedActions approved, CommandCatalog catalog, ProgramIdentity program,
        PublicKey key, DateTimeOffset expires, ReadOnlySpan<ProgramAction> actions)
    {
        if (program.Value == Guid.Empty || key is null || expires == default
            || approved.RulesId != catalog.RulesId || actions.Length > approved.Routes.Sum(static r => r.Actions.Length))
        {
            return null;
        }

        Dictionary<ProgramAction, string> selected = [];
        foreach (ProgramAction action in actions)
        {
            if (string.IsNullOrEmpty(action.Address) || !SiteCheck.IsFieldName(action.Name)
                || approved.Find(action.Address, action.Name)?.Allow is not ProgramAccess
                || !catalog.Operations.TryGetValue(action.Name, out var command) || !command.ProgramOnly
                || command.NeedsActor || command.GuestKey.HasValue || !selected.TryAdd(action, command.Id))
            {
                return null;
            }
        }

        try
        {
            using ECDsa? signing = key.GetECDsaPublicKey();
            return ProgramSignature.Supported(signing)
                ? new(program, key.ExportSubjectPublicKeyInfo(), expires, approved.RulesId, selected) : null;
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    internal bool Matches(CommandCatalog current) =>
        current.RulesId == RulesId && commands.All(item =>
            current.Ids.TryGetValue(item.Key.Name, out string? actual) && item.Value == actual);

    internal bool Covers(ProgramAction action, CommandCatalog current) =>
        current.RulesId == RulesId && commands.TryGetValue(action, out string? expected)
        && current.Ids.TryGetValue(action.Name, out string? actual) && expected == actual;

    internal string Definition() =>
        JsonSerializer.Serialize(new ProgramDefinition(publicKeyInfo, [.. commands.Keys]), ProgramJson.Default.ProgramDefinition);

    internal static ProgramPermissions? Restore(ApprovedActions approved, CommandCatalog catalog, ProgramIdentity program,
        string definition, DateTimeOffset expires)
    {
        try
        {
            if (definition.Length > Frame.Most || JsonSerializer.Deserialize(definition, ProgramJson.Default.ProgramDefinition)
                is not { PublicKey.Length: > 0, Actions: not null } saved)
            {
                return null;
            }

            PublicKey key = PublicKey.CreateFromSubjectPublicKeyInfo(saved.PublicKey, out int read);
            return read == saved.PublicKey.Length ? Propose(approved, catalog, program, key, expires, saved.Actions) : null;
        }
        catch (Exception error) when (error is JsonException or CryptographicException or ArgumentException)
        {
            return null;
        }
    }

    private string ComputeReviewId()
    {
        using MemoryStream buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartArray();
            writer.WriteStringValue(Program.Value);
            writer.WriteStringValue(PublicKeyId);
            writer.WriteStringValue(Expires.UtcDateTime);
            writer.WriteStringValue(RulesId);
            foreach (var (action, command) in commands.OrderBy(static x => x.Key.Address, StringComparer.Ordinal)
                .ThenBy(static x => x.Key.Name, StringComparer.Ordinal))
            {
                writer.WriteStringValue(action.Address);
                writer.WriteStringValue(action.Name);
                writer.WriteStringValue(command);
            }

            writer.WriteEndArray();
        }

        return "v1-program-" + Convert.ToHexStringLower(SHA256.HashData(buffer.GetBuffer().AsSpan(0, (int)buffer.Length)));
    }
}

internal sealed record ProgramDefinition(byte[] PublicKey, ProgramAction[] Actions);

[JsonSourceGenerationOptions(UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false,
    RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
[JsonSerializable(typeof(ProgramDefinition))]
internal sealed partial class ProgramJson : JsonSerializerContext;
