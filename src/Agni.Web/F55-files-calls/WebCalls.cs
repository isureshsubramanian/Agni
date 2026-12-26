using System.Collections.Concurrent;
using System.Text.Json;
using Agni.Runtime;

namespace Agni.Web;

public static class WebCalls
{
    private static readonly ConcurrentDictionary<string, Outgoing> s_sites = new(StringComparer.Ordinal);

    internal static Func<string, Outgoing>? MakeForTests { get; set; }

    public static async Task<string> Send(string method, string site, AgniList<string> pieces, AgniList<string> query,
        string bearer, bool hasBearer, string body, bool hasBody, SourceLocation location)
    {
        ArgumentNullException.ThrowIfNull(bearer);
        ArgumentNullException.ThrowIfNull(body);
        ContainedWork.Continue();
        Func<string, Outgoing>? pretended = PretendedSites.Now;
        if (WebCallChecks.Refusal(method, pretended is not null) is { } refusal)
        {
            ProgramStop.Stop(StopKind.WebCallRefused, location, refusal);
        }

        string[] path = WebAddressParts.Items(pieces);
        string[] pairs = WebAddressParts.Items(query);
        if (WebCallChecks.NotSent(site, path, pairs, bearer, hasBearer) is not null)
        {
            return CallAnswer.Make(CallAnswer.NotSent, string.Empty);
        }

        JsonElement? content = null;
        if (hasBody)
        {
            using var document = JsonDocument.Parse(body);
            content = document.RootElement.Clone();
        }

        Outgoing outgoing = pretended?.Invoke(site) ?? s_sites.GetOrAdd(site, static name => MakeForTests?.Invoke(name) ?? new Outgoing([name]));
        CancellationToken stop = ContainedWork.Token;
        try
        {
            JsonElement answer = await ContainedWork.Until(outgoing.SendAsync(Method(method), site, path, Pairs(pairs),
                hasBearer ? new OutgoingSecret(bearer) : null, content, stop)).ConfigureAwait(false);
            ContainedWork.Continue();
            return CallAnswer.Make(CallAnswer.Answered, answer.ValueKind == JsonValueKind.Undefined ? string.Empty : answer.GetRawText());
        }
        catch (OutgoingCallException error)
        {
            ContainedWork.Continue();
            return error.Failure switch
            {
                OutgoingFailure.TimedOut => CallAnswer.Make(CallAnswer.TimedOut, string.Empty),
                OutgoingFailure.Status => CallAnswer.WithStatus(error.Status),
                OutgoingFailure.BadAnswer => CallAnswer.Make(CallAnswer.BadAnswer, string.Empty),
                _ => CallAnswer.Make(CallAnswer.Unreachable, string.Empty),
            };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            ContainedWork.Continue();
            throw;
        }
    }

    internal static void Forget() => s_sites.Clear();

    private static HttpMethod Method(string method) => method switch
    {
        "get" => HttpMethod.Get,
        "post" => HttpMethod.Post,
        "put" => HttpMethod.Put,
        "delete" => HttpMethod.Delete,
        _ => throw new ArgumentOutOfRangeException(nameof(method), method, "This is not a method of a web call."),
    };

    private static KeyValuePair<string, string>[]? Pairs(string[] pairs)
    {
        if (pairs.Length == 0)
        {
            return null;
        }

        var made = new KeyValuePair<string, string>[pairs.Length / 2];
        for (int i = 0; i < made.Length; i++)
        {
            made[i] = new(pairs[2 * i], pairs[2 * i + 1]);
        }

        return made;
    }
}
