using System.ClientModel;
using System.Text;
using Agni.AssistAdapter;
using Microsoft.Extensions.AI;

const int MostRequestCharacters = 16 * 1024 * 1024;
const int MostMessageCharacters = 300;

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stop.Cancel();
};

string[] secrets =
[
    Environment.GetEnvironmentVariable(Providers.OpenAiKeyVariable) ?? string.Empty,
    Environment.GetEnvironmentVariable(Providers.AzureKeyVariable) ?? string.Empty,
];

try
{
    string provider = Providers.ProviderName(Environment.GetEnvironmentVariable);
    string input = await ReadInputAsync(stop.Token).ConfigureAwait(false);
    AdapterRequest request = AdapterRequest.Parse(input);
    string answer;
    if (provider == Providers.Echo)
    {
        answer = EchoReplies.For(request);
    }
    else
    {
        using IChatClient client = Providers.Create(provider, Environment.GetEnvironmentVariable);
        ChatResponse response = await client.GetResponseAsync(Prompts.Messages(request), cancellationToken: stop.Token).ConfigureAwait(false);
        answer = Prompts.CleanReply(response.Text, request.ReplyShape);
    }

    if (answer.Length == 0)
    {
        return Fail("the model gave an empty answer", AdapterException.Failed);
    }

    using Stream output = Console.OpenStandardOutput();
    byte[] bytes = new UTF8Encoding(false).GetBytes(answer + "\n");
    await output.WriteAsync(bytes, stop.Token).ConfigureAwait(false);
    await output.FlushAsync(stop.Token).ConfigureAwait(false);
    return 0;
}
catch (AdapterException failure)
{
    return Fail(failure.Message, failure.ExitCode);
}
catch (OperationCanceledException)
{
    return Fail("stopped before the model answered", AdapterException.Failed);
}
catch (Exception failure) when (failure is not OutOfMemoryException)
{
    return Fail(Describe(failure), AdapterException.Failed);
}

static string Describe(Exception failure)
{
    Exception current = failure;
    while (current is AggregateException { InnerExceptions.Count: > 0 } many)
    {
        current = many.InnerExceptions[0];
    }

    return current switch
    {
        ClientResultException { Status: > 0 } refused => $"the provider refused the request (HTTP {refused.Status})",
        HttpRequestException { StatusCode: { } code } => $"the provider refused the request (HTTP {(int)code})",
        ClientResultException or HttpRequestException => "could not reach the provider",
        OperationCanceledException => "the provider did not answer in time",
        _ => $"{current.GetType().Name}: {current.Message}",
    };
}

int Fail(string message, int exitCode)
{
    string text = message.ReplaceLineEndings(" ");
    foreach (string secret in secrets)
    {
        if (secret.Length > 0)
        {
            text = text.Replace(secret, "***", StringComparison.Ordinal);
        }
    }

    if (text.Length > MostMessageCharacters)
    {
        text = text[..MostMessageCharacters];
    }

    Console.Error.WriteLine($"agni-assist-adapter: {text}");
    return exitCode;
}

static async Task<string> ReadInputAsync(CancellationToken cancellationToken)
{
    using Stream stream = Console.OpenStandardInput();
    using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
    var builder = new StringBuilder();
    char[] buffer = new char[8192];
    while (true)
    {
        int count;
        try
        {
            count = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false);
        }
        catch (DecoderFallbackException)
        {
            throw new AdapterException("the request on standard input is not valid UTF-8", AdapterException.BadRequest);
        }

        if (count == 0)
        {
            break;
        }

        if (builder.Length + count > MostRequestCharacters)
        {
            throw new AdapterException("the request on standard input is too long", AdapterException.BadRequest);
        }

        builder.Append(buffer, 0, count);
    }

    if (builder.Length == 0)
    {
        throw new AdapterException("nothing was sent on standard input", AdapterException.BadRequest);
    }

    return builder.ToString();
}
