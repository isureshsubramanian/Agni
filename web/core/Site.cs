using System.Text.Json;
using System.Text.Json.Serialization;

namespace AgniWeb;

public sealed record Site(int Port, IReadOnlyList<SiteAddress> Addresses, IReadOnlyList<TestPerson> People)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public JsonElement Declarations { get; init; }
}

public sealed record SiteAddress(string Method, string Path, string Access, IReadOnlyList<Field> Takes, IReadOnlyList<Field> Gives, int MostBytes)
{
    public const string Everybody = "everybody";
    public const string SignedIn = "signed-in";

    [JsonIgnore]
    public string Name => $"{Method} {Path}";
}

public sealed record Field(string Name, string Kind, long Least, long Most, bool Personal)
{
    public const string TextKind = "text";
    public const string NumberKind = "number";
    public const string YesNoKind = "yes-no";
}

public sealed record TestPerson(string Name, IReadOnlyList<string> Roles);

public sealed record StartOrder(Site Site, string SettingsText, string Folder, string Program, IReadOnlyList<string> Arguments)
{
    [JsonRequired]
    public string Library { get; init; } = LibraryVersion.Text;
}

public sealed record Question(string Address, string Person, string Body);

public sealed record Reply(int Status, string Body)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Action { get; init; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(Site))]
[JsonSerializable(typeof(StartOrder))]
[JsonSerializable(typeof(Question))]
[JsonSerializable(typeof(Reply))]
public sealed partial class WireJson : JsonSerializerContext;
