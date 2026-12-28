using System.Text.Json.Serialization;
using AgniWeb;

namespace AgniWatch.Addresses;

public sealed record AddressList(int Port, string Folder, SiteAddress[] Addresses);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    RespectRequiredConstructorParameters = true,
    AllowDuplicateProperties = false)]
[JsonSerializable(typeof(AddressList))]
internal sealed partial class AddressListJson : JsonSerializerContext;
