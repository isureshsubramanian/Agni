using System.ClientModel;
using Microsoft.Extensions.AI;
using OllamaSharp;
using OpenAI;

namespace Agni.AssistAdapter;

internal static class Providers
{
    public const string ProviderVariable = "AGNI_ADAPTER_PROVIDER";

    public const string ModelVariable = "AGNI_ADAPTER_MODEL";

    public const string EndpointVariable = "AGNI_ADAPTER_ENDPOINT";

    public const string OpenAiKeyVariable = "OPENAI_API_KEY";

    public const string AzureKeyVariable = "AZURE_OPENAI_API_KEY";

    public const string Echo = "echo";

    private static readonly Uri DefaultOllama = new("http://localhost:11434");

    public static string ProviderName(Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        string? provider = read(ProviderVariable)?.Trim().ToUpperInvariant();
        return provider switch
        {
            "OPENAI" => "openai",
            "AZURE" => "azure",
            "OLLAMA" => "ollama",
            "ECHO" => Echo,
            null or "" => throw new AdapterException($"set {ProviderVariable} to openai, azure or ollama", AdapterException.BadRequest),
            _ => throw new AdapterException($"{ProviderVariable} must be openai, azure or ollama", AdapterException.BadRequest),
        };
    }

    public static IChatClient Create(string provider, Func<string, string?> read)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(read);
        string model = Required(read, ModelVariable);
        return provider switch
        {
            "openai" => OpenAi(model, Required(read, OpenAiKeyVariable), OptionalEndpoint(read)),
            "azure" => Azure(model, Required(read, AzureKeyVariable), RequiredEndpoint(read)),
            _ => new OllamaApiClient(OptionalEndpoint(read) ?? DefaultOllama, model),
        };
    }

    private static IChatClient OpenAi(string model, string key, Uri? endpoint)
    {
        var options = new OpenAIClientOptions();
        if (endpoint is not null)
        {
            options.Endpoint = endpoint;
        }

        return new OpenAIClient(new ApiKeyCredential(key), options).GetChatClient(model).AsIChatClient();
    }

    private static IChatClient Azure(string deployment, string key, Uri endpoint)
    {
        string root = endpoint.GetLeftPart(UriPartial.Authority);
        var options = new OpenAIClientOptions { Endpoint = new Uri(root + "/openai/v1/") };
        return new OpenAIClient(new ApiKeyCredential(key), options).GetChatClient(deployment).AsIChatClient();
    }

    private static string Required(Func<string, string?> read, string name)
    {
        string? value = read(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new AdapterException($"set {name}", AdapterException.BadRequest);
        }

        return value.Trim();
    }

    private static Uri RequiredEndpoint(Func<string, string?> read) =>
        OptionalEndpoint(read) ?? throw new AdapterException($"set {EndpointVariable} to the Azure OpenAI resource address", AdapterException.BadRequest);

    private static Uri? OptionalEndpoint(Func<string, string?> read)
    {
        string? value = read(EndpointVariable);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!Uri.TryCreate(value.Trim(), UriKind.Absolute, out Uri? uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            throw new AdapterException($"{EndpointVariable} is not an http or https address", AdapterException.BadRequest);
        }

        return uri;
    }
}
