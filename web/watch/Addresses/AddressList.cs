using System.Text.Json.Serialization;

namespace AgniWatch.Addresses;

public sealed record AddressList(int Port, string Folder, ListedAddress[] Addresses);

public sealed record ListedAddress(string Method, string Path, string Access, IReadOnlyList<ListedField> Takes, IReadOnlyList<ListedField> Gives, int MostBytes)
{
    public const string Everybody = "everybody";
    public const string SignedIn = "signed-in";
}

public sealed record ListedField(string Name, string Kind, long Least, long Most, bool Personal)
{
    public const string TextKind = "text";
    public const string NumberKind = "number";
    public const string YesNoKind = "yes-no";
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(AddressList))]
internal sealed partial class AddressListJson : JsonSerializerContext;
